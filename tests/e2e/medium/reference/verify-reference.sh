#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
output=$(realpath -m "${1:-$here/.mutation-output}")
mkdir -p "$output"
# 子 process (build とテスト) ごとの期限の秒数。期限切れはこの検査の対象でないので、混んだ機の build も収まる上限にする
child_timeout=1800
source "$repo/tests/e2e/medium/scratch.sh"
# 別の作業木の中に置いた作業木で走らせる。外側の設定は、作業木の設定で探索が終わるので、元の build からも隔離した build からも読まれない
outer=$(mktemp -d)
discard_on_success "$outer"
git -C "$outer" init -q
printf '%s\n' '<Project><Import Project="read-by-mistake.props" /></Project>' > "$outer/Directory.Build.props"
printf '%s\n' 'root = true' > "$outer/.editorconfig"
fixture="$outer/worktrees/nested"
mkdir -p "$fixture"/{Inputs,Target,Consumer,Tests,Analyzer}
git -C "$fixture" init -q
printf '%s\n' 'root = true' > "$fixture/.editorconfig"

cat > "$fixture/Directory.Build.props" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
EOF
cat > "$fixture/Inputs/Target.props" <<'EOF'
<Project>
  <ItemGroup>
    <Compile Include="$(MSBuildThisFileDirectory)Operands.cs" Link="Operands.cs" />
  </ItemGroup>
</Project>
EOF
printf '%s\n' 'public static class Operands { public const int StartingValue = 9; }' > "$fixture/Inputs/Operands.cs"
# csc の後に中間 assembly を受け取る task があるので、run の const の編集も assembly を差し替えずに増分 build で判定する
cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="../Inputs/Target.props" />
  <Target Name="StampAssembly" AfterTargets="CoreCompile"><Exec Command="echo @(IntermediateAssembly->'%(FullPath)')" /></Target>
</Project>
EOF
cat > "$fixture/Target/Functions.cs" <<'EOF'
public static partial class Functions
{
    public static int Transform(int value) => value + 2;
    public static int Unused(int value) => value + 3;
    public static int Available(int value) => value + 4;
}
EOF
cat > "$fixture/Target/Constants.cs" <<'EOF'
public static partial class Functions { public const int Limit = Operands.StartingValue + 1; }
EOF
cat > "$fixture/Consumer/Consumer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup><ProjectReference Include="../Target/Target.csproj" /></ItemGroup>
</Project>
EOF
printf '%s\n' 'public static class Consumer { public static int Inlined() => Functions.Limit; }' > "$fixture/Consumer/Consumer.cs"
cat > "$fixture/Analyzer/Analyzer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup>
</Project>
EOF
cat > "$fixture/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Consumer/Consumer.csproj" />
    <ProjectReference Include="../Analyzer/Analyzer.csproj" OutputItemType="Analyzer"
                      ReferenceOutputAssembly="false" SkipGetTargetFrameworkProperties="true" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/Tests/ReferenceTests.cs" <<'EOF'
using System;
using System.IO;
using Xunit;
public sealed class ReferenceTests
{
    [Fact] public void ConsumerUsesInlinedConst() => Assert.Equal(10, Consumer.Inlined());
    [Fact] public void RuntimeArithmetic() => Assert.Equal(6, Functions.Transform(4));
    [Fact] public void SuiteControl()
    {
        Assert.False(Environment.GetEnvironmentVariable("MUTATION_REFERENCE_FAIL_CONTROL") == "1");
        if (Environment.GetEnvironmentVariable("MUTATION_REFERENCE_FAIL_WORKER") == "1")
        {
            Assert.NotEqual("Mutation.Worker", System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name);
        }
    }
    [Fact] public void CrashOnMutatedInput()
    {
        if (Functions.Available(4) != 8) Environment.Exit(23);
    }
    [Fact] public void OptionalFixture()
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "../../../Data/fixture.txt"))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, "fixture.txt")))
        {
            Assert.Equal(7, Functions.Unused(4));
        }
    }
}
EOF
source_hash=$(sha256sum "$fixture/Target/Functions.cs")
common=(--project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" --timeout "$child_timeout")

invoke() {
  local label=$1 expected=$2
  shift 2
  mkdir -p "$output/$label"
  local status=0
  dotnet "$cli" reference "${common[@]}" --output "$output/$label" "$@" \
    >"$output/$label/stdout" 2>"$output/$label/stderr" || status=$?
  echo "$status" >"$output/$label/exit"
  if [[ "$status" != "$expected" ]]; then
    tail -n 20 -- "$output/$label/"{stdout,stderr}
    echo "$label: expected $expected, got $status" >&2
    return 1
  fi
}

invoke list 0 --list --framework NET10.0
catalog="$output/list/reference/candidates.json"
key() {
  jq -er --arg original "$1" --arg patch "$2" \
    '.candidates | map(select(.original == $original and .sourceEdit.text == $patch)) | select(length == 1) | .[0].key' "$catalog"
}
const_key=$(key 'Operands.StartingValue + 1' '-')
runtime_key=$(key 'value + 2' '-')
unused_key=$(key 'value + 3' '-')
crash_key=$(key 'value + 4' '-')
jq -e --arg key "$const_key" '.candidates[] | select(.key == $key) | .schemata.admissible == false' "$catalog" >/dev/null

invoke const 0 --mutant "$const_key"
invoke runtime 0 --mutant "$runtime_key"
for pair in 'const ConsumerUsesInlinedConst' 'runtime RuntimeArithmetic'; do
  read -r label killer <<< "$pair"
  jq -e --arg killer "$killer" '
    .verdict.status == "Killed" and
    (.verdict.killedBy | length == 1 and (.[0].name | endswith($killer))) and
    (.baseline.results | all(.outcome == "Passed")) and
    ([.baseline.results[].name] | sort) ==
      (["ConsumerUsesInlinedConst", "RuntimeArithmetic", "SuiteControl", "CrashOnMutatedInput", "OptionalFixture"]
       | map("ReferenceTests." + .) | sort) and
    ([.baseline.results[].name] | sort) == ([.mutant.results[].name] | sort) and
    (.candidate.sourceEdit.mutatedSpan.line > 0)
  ' "$output/$label/reference/result.json" >/dev/null
done

MUTATION_REFERENCE_FAIL_CONTROL=1 invoke preexisting 3 --mutant "$unused_key"
jq -e '.verdict.reason == "baseline-failures" and .mutant == null' "$output/preexisting/reference/result.json" >/dev/null
invoke crash 3 --mutant "$crash_key"
jq -e '.verdict.status == "Unjudged"' "$output/crash/reference/result.json" >/dev/null
invoke uid-not-supported 1 --mutant "$runtime_key" --test-uid 'not-a-vstest-filter'
grep -q 'Vstest' "$output/uid-not-supported/stderr"
invoke stale-key 1 --mutant "$runtime_key.changed"
grep -q 'select' "$output/stale-key/stderr"
[[ "$source_hash" == "$(sha256sum "$fixture/Target/Functions.cs")" ]]
[[ ! -d "$fixture/Target/obj" && ! -d "$fixture/Tests/bin" ]]
printf 'bin/\nobj/\n' > "$fixture/.gitignore"
set +e
dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --framework net10.0 --output "$output/hybrid" --keep-work --ignore-operators MethodBodyNullifier --detection-matrix >"$output/hybrid.log" 2>&1
status=$?
set -e
# Available の変異だけが exit 23 で worker を落とし、落とすテスト CrashOnMutatedInput に絞って検出にする。他の変異、とりわけ利用側に埋め込まれた const を巻き添えにしない。
# 絞った行は他のテストを走らせないので検出行列がそろわず、行列を求めた走行は判定がそろっていても終了コード 3 になる
[[ $status == 3 ]] || { cat "$output/hybrid.log"; exit 1; }
report="$output/hybrid/reports/mutation-report.json"
jq -e --arg const "$const_key" --arg runtime "$runtime_key" --arg crash "$crash_key" '
  [.files[].mutants[]] as $mutants | [.testFiles[].tests[]] as $tests |
  ($mutants | any(.referenceKey == $runtime and .engine == "schemata" and .status == "Killed")) and
  .run.unjudged == 0 and (.run.incompleteSuiteMatrices | length == 1) and
  ($mutants | map(select(.referenceKey == $crash)) | length == 1 and .[0].status == "Killed" and .[0].matrixComplete == false and
    (.[0].killedBy[0] as $id | $tests | any(.id == $id and (.name | endswith("CrashOnMutatedInput"))))) and
  ($mutants | map(select(.referenceKey == $const and .engine == "source" and .matrixComplete == true and .status == "Killed")) |
    length == 1 and (.[0].killedBy[0] as $id | $tests | any(.id == $id and (.name | endswith("ConsumerUsesInlinedConst")))))
' "$report" >/dev/null
target=$(jq -er '.testFiles | keys | select(length == 1) | .[0]' "$report")
# 演算子を絞った走行の保存は、指定ごとの root(selections/<鍵>)に置かれる
snapshots=("$output/hybrid"/selections/*/work/"$target"/snapshot.json)
[[ ${#snapshots[@]} == 1 && -f "${snapshots[0]}" ]]
snapshot=${snapshots[0]}
jq -e --arg target "$target" --arg key "$const_key" --slurpfile report "$report" '
  [.files[][]] as $saved |
  [.tests[].id] as $ids |
  [$report[0].files[].mutants[]] as $reported |
  (.compilationFingerprint | type) == "string" and (.closureIdentity | type) == "string" and
  ($ids | sort) == ([$report[0].testFiles[$target].tests[].id] | sort) and
  ($saved | map({referenceKey, status}) | sort_by(.referenceKey, .status)) ==
    ($reported | map({referenceKey, status}) | sort_by(.referenceKey, .status)) and
  ($saved | map(select(.referenceKey == $key)) | length == 1 and
    (.[0].killedBy as $id | ($id | startswith("reference/trx/")) and ($ids | index($id) != null)))
' "$snapshot" >/dev/null
[[ ! -e "${snapshot%.json}.verdicts.jsonl" ]]
echo 'ok: strict run judges consumer-inlined const and runtime expression by their distinct engines'

compact=$(mktemp -d "$output/source-retention-XXXXXXXX")
dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --mutate Constants.cs --operators BinaryOperatorMutator --detection-matrix --output "$compact"
source_json=$(jq -er --arg key "$const_key" \
  '[.files[].mutants[]] | select(length == 1) | .[0] | select(.referenceKey == $key and .status == "Killed" and .engine == "source") | .sourceEvidence' \
  "$compact/reports/mutation-report.json")
for phase in baseline mutant; do
  trx=$(jq -er --arg phase "$phase" '.[$phase].reportPath' "$compact/reports/$source_json")
  [[ -s "$trx" ]]
done
[[ -z $(find "$compact" -type f \( -name '*.binlog' -o -name '*.dll' -o -name '*.html' \) -print -quit) ]]
echo 'ok: compact source replay retains the referenced JSON and native TRX reports'

failing=$(mktemp -d "$output/worker-baseline-fails-XXXXXXXX")
status=0
MUTATION_REFERENCE_FAIL_WORKER=1 dotnet "$cli" run \
  --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --output "$failing" --ignore-operators MethodBodyNullifier \
  >"$failing.log" 2>&1 || status=$?
[[ $status == 1 ]] || { cat "$failing.log"; exit 1; }
jq -e --arg target "$target" '
  .run.state == "failed" and .run.complete == false and .files == {} and
  (.run.failureReasons[$target] | contains("baseline did not pass"))
' "$failing/reports/mutation-report.json" >/dev/null
[[ -z $(find "$failing" -path '*/reference/*' -name '*.trx' -print -quit) ]]
echo 'ok: a failed worker baseline ends the target before any source replay'

invoke warm-list 0 --list
jq -e --arg key "$unused_key" 'any(.candidates[]; .key == $key)' "$output/warm-list/reference/candidates.json" >/dev/null

printf '/Tests/Data/\n' >> "$fixture/.gitignore"
mkdir -p "$fixture/Tests/Data"
printf 'fixture\n' > "$fixture/Tests/Data/fixture.txt"
invoke ignored-source 1 --mutant "$unused_key"
grep -Fq "(inputs): Git の無視対象 'Tests/Data'" "$output/ignored-source/stderr"
[[ ! -e "$output/ignored-source/reference/result.json" ]]
# 宣言は確かめず利用者の申告として省くので、OptionalFixture が読む fixture を省いた写しでは Unused の変異が生存する。
(cd "$fixture" && invoke ignored-source-declared 2 --mutant "$unused_key" --omit-ignored Tests/Data)
jq -e --arg data "$(cd "$fixture" && pwd -P)/Tests/Data" '.verdict.status == "Survived" and .target.omittedIgnored == [$data]' \
  "$output/ignored-source-declared/reference/result.json" >/dev/null
invoke ignored-absolute 1 --mutant "$unused_key" --omit-ignored "$fixture/Tests/Data"
grep -Fq -- '--omit-ignored' "$output/ignored-absolute/stderr"
rm -- "$fixture/Tests/Data/fixture.txt"
rmdir -- "$fixture/Tests/Data"

# 生成先に手で置いた file、別の構成の生成物、テストの結果、build しない project と消した project の残り、作業木の中の道具の出力先は宣言なしで省く。
printf 'fixture\n' > "$fixture/Tests/bin/Debug/net10.0/fixture.txt"
mkdir -p "$fixture/Tests/bin/Release/net8.0" "$fixture/Tests/TestResults" "$fixture/Unbuilt/bin/Debug" "$fixture/Removed/obj" "$fixture/.mutation-output/reports"
touch "$fixture/Tests/bin/Release/net8.0/Stale.dll" "$fixture/Tests/TestResults/run.trx" "$fixture/Unbuilt/Unbuilt.csproj" "$fixture/Unbuilt/bin/Debug/Unbuilt.dll" \
  "$fixture/Removed/obj/project.assets.json" "$fixture/.mutation-output/reports/mutation-report.json"
printf 'TestResults/\n.mutation-output/\n' >> "$fixture/.gitignore"
invoke ignored-output 2 --mutant "$unused_key"
jq -e '.verdict.status == "Survived" and .target.omittedIgnored == []' "$output/ignored-output/reference/result.json" >/dev/null
echo 'ok: build and tool outputs are left out without a declaration; other ignored fixtures refuse judgement unless declared omitted'
