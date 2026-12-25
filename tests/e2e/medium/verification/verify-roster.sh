#!/usr/bin/env bash
# 同じ UID の従来行を通しても、変異を読み込むと theory の行が増える場合は生存と断定できない。
# run は変異後の名簿の全行を新規 process で走らせ、増えた行の失敗で検出する。基準経路は同じ UID の行だけを照合し、増えた行の失敗を帰属させない。
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
fixture="$repo/tests/performance/redesign/workloads/oracle"
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
output=$(realpath -m "${1:-$root/out}")
cp "$fixture/Directory.Build.props" "$root/"; printf 'bin/\nobj/\n' >"$root/.gitignore"; git -C "$root" init -q
for project in Oracle.Target Oracle.Target.Tests; do mkdir "$root/$project"; cp "$fixture/$project/$project.csproj" "$root/$project/"; done
cat >"$root/Oracle.Target/Calc.cs" <<'CS'
public class Calc { public static int Limit(int a,int b) => a + b; }
CS
cat >"$root/Oracle.Target.Tests/Tests.cs" <<'CS'
using Xunit;
public class Suite {
    public static IEnumerable<object[]> Cases() {
        yield return new object[]{0};
        if (Calc.Limit(3,1) == 2) yield return new object[]{1};
    }
    [Theory,MemberData(nameof(Cases))] public void Existing_rows_pass(int row) => Assert.Equal(0,row);
}
CS
args=(--project "$root/Oracle.Target/Oracle.Target.csproj" --test-project "$root/Oracle.Target.Tests/Oracle.Target.Tests.csproj")
rc=0; dotnet "$cli" run "${args[@]}" --ignore-operators MethodBodyNullifier --output "$output/run" || rc=$?
report="$output/run/reports/mutation-report.json"
jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Killed" and (.[0].killedBy | length)==1' "$report" >/dev/null
[[ $rc == 0 ]]
key=$(jq -er '.files[].mutants[].referenceKey' "$report")
rc=0; dotnet "$cli" reference "${args[@]}" --mutant "$key" --output "$output/reference-run" || rc=$?
[[ $rc == 3 ]]
jq -e '.verdict.status=="Unjudged" and (.baseline.results|length)==1 and (.mutant.results|length)==2' "$output/reference-run/reference/result.json" >/dev/null
echo 'ok: run killed the mutant by the row it added in the mutated roster; native source ran both theory rows without attributing the new failure'
