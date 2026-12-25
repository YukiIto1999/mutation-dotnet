#!/usr/bin/env bash
# A pair of collections that cannot both pass when a runner silently serializes them.
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
fixture=$repo/tests/performance/redesign/workloads/oracle
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/out}"); mkdir -p "$out" "$root/Oracle.Target" "$root/Oracle.Target.Tests"
cp "$fixture/Directory.Build.props" "$root/"; printf '<Project/>\n' >"$root/Directory.Packages.props"
for p in Oracle.Target Oracle.Target.Tests; do cp "$fixture/$p/$p.csproj" "$root/$p/"; done
cd "$root"; git init -q
printf 'bin/\nobj/\n' >.gitignore
printf '<Project><ItemGroup><None Update="xunit.runner.json" CopyToOutputDirectory="PreserveNewest"/><RuntimeHostConfigurationOption Include="Oracle.CollectionGate" Value="true"/></ItemGroup></Project>\n' > Directory.Build.targets
sut=Oracle.Target/Oracle.Target.csproj; suite=Oracle.Target.Tests/Oracle.Target.Tests.csproj
original='public static class Calculator { public static int Combine(int a,int b) => a + b; }'
printf '%s\n' "$original" >Oracle.Target/Calculator.cs
cat >Oracle.Target.Tests/Tests.cs <<'CS'
using Xunit;
public static class Rendezvous {
    private static readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int count;
    public static Task Meet() {
        Assert.True(AppContext.TryGetSwitch("Oracle.CollectionGate", out var on) && on);
        if (Interlocked.Increment(ref count) == 2) ready.SetResult();
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
public class FirstCollection { [Fact] public async Task Adds() { await Rendezvous.Meet(); Assert.Equal(5, Calculator.Combine(3,2)); } }
public class OtherCollection { [Fact] public async Task Peer() { await Rendezvous.Meet(); } }
CS
for parallel in true false; do
    printf '{"parallelizeTestCollections":%s,"maxParallelThreads":2}\n' "$parallel" > Oracle.Target.Tests/xunit.runner.json
    native=0; dotnet test "$suite" --logger "trx;LogFileName=$out/original-$parallel.trx" >"$out/native-$parallel.log" 2>&1 || native=$?
    public=0; dotnet "$cli" run --project "$sut" --test-project "$suite" --mode strict --detection-matrix --ignore-operators MethodBodyNullifier --output "$out/$parallel" >"$out/public-$parallel.log" 2>&1 || public=$?
    if [[ $parallel == true ]]; then
        [[ $native == 0 && $public == 0 ]]
        jq -e '([.testFiles[].tests[]] | INDEX(.id)) as $t | .run.complete and ([.files[].mutants[]] | length==1 and (.[0] | .matrixComplete and .testsCompleted==2 and .notRunTestIds==[] and .status=="Killed" and (.killedBy | map($t[.].name))==["FirstCollection.Adds"]))' "$out/$parallel/reports/mutation-report.json" >/dev/null
        # 一件ずつ順に走らせる対照では互いを待つテストが通らないので、共有の実行で証明せず、全名簿の新規 process で判定する
        dotnet "$cli" run --project "$sut" --test-project "$suite" --mode strict --recheck --ignore-operators MethodBodyNullifier --output "$out/ordered" >"$out/public-ordered.log" 2>&1
        jq -e '([.testFiles[].tests[]] | INDEX(.id)) as $t | .run.complete and ([.files[].mutants[]] | length==1 and (.[0] | .status=="Killed" and .proof=="isolated" and (.killedBy | map($t[.].name))==["FirstCollection.Adds"]))' "$out/ordered/reports/mutation-report.json" >/dev/null
        printf '%s\n' "${original/a + b/a - b}" >Oracle.Target/Calculator.cs
        edited=0; dotnet test "$suite" --logger "trx;LogFileName=$out/edited.trx" >"$out/edited.log" 2>&1 || edited=$?
        [[ $edited == 1 ]]; printf '%s\n' "$original" >Oracle.Target/Calculator.cs
    else
        [[ $native == 1 && $public == 1 ]]
        jq -e '.run.complete==false and (.files|length)==0 and any(.run.failureReasons[];contains("original baseline"))' "$out/$parallel/reports/mutation-report.json" >/dev/null
    fi
done
python3 - "$out" <<'PY'
from pathlib import Path
from xml.etree import ElementTree as ET
import sys
r=Path(sys.argv[1]); rows=lambda f: {t.get('testName'):t.get('outcome') for t in ET.parse(r/f).findall('.//{*}UnitTestResult')}
a,b,c=map(rows,['original-true.trx','edited.trx','original-false.trx']);assert a=={'FirstCollection.Adds':'Passed','OtherCollection.Peer':'Passed'} and b==a|{'FirstCollection.Adds':'Failed'} and a.keys()==c.keys() and 'Failed' in c.values()
print('PASS: native and public parallel collections; one genuine killer, two complete UIDs; serialized original rejected')
PY
