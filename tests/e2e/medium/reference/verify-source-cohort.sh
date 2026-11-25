#!/usr/bin/env bash
# review の単体ソース候補群が元の build と元の全テストを一度だけ共有し、各変異は原本から写し直した同じ path で判定されること、
# strict は候補ごとに元の build と元のテストをやり直すことを、実 SDK の build hook と native テストの起動記録で数える。
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-"$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"}
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
fixture=$scratch/input
output=$(realpath -m "${1:-$scratch/output}")
mkdir -p "$output" "$fixture"/{Target,Tests}
git -C "$fixture" init -q
printf 'bin/\nobj/\n' > "$fixture/.gitignore"

# 基準経路の作業領域で build したテスト project だけを、build 一回につき一行記録する
cat > "$fixture/Directory.Build.targets" <<'EOF'
<Project>
  <Target Name="CountCohortBuild" AfterTargets="Build"
          Condition="'$(MSBuildProjectName)' == 'Tests' and '$(COHORT_BUILD_LOG)' != ''">
    <WriteLinesToFile File="$(COHORT_BUILD_LOG)" Lines="$(MSBuildProjectDirectory)" />
  </Target>
</Project>
EOF
cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
</Project>
EOF
# 定数の初期化子は schemata が注入できず、三件とも単体ソースで判定する
cat > "$fixture/Target/Values.cs" <<'EOF'
public static class Values
{
    public const int Limit = 9 + 1;
    public const int Count = 3 - 1;
    public const int Spare = 5 + 1;
}
EOF
cat > "$fixture/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <EnableMSTestRunner>true</EnableMSTestRunner>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="MSTest" Version="4.5.1" />
    <PackageReference Include="Microsoft.Testing.Extensions.TrxReport" Version="2.5.1" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/Tests/ValueTests.cs" <<'EOF'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
[assembly: DoNotParallelize]

[TestClass]
public sealed class ValueTests
{
    [AssemblyInitialize]
    public static void RecordProcess(TestContext context)
    {
        if (Environment.GetEnvironmentVariable("COHORT_TEST_LOG") is { Length: > 0 } log)
        {
            File.AppendAllText(log, AppContext.BaseDirectory + Environment.NewLine);
        }
    }

    public static IEnumerable<object[]> Rows => Enumerable.Range(0, Values.Count).Select(row => new object[] { row });

    [TestMethod] public void UsesLimit() => Assert.AreEqual(10, Values.Limit);

    [TestMethod] public void SpareIsPositive() => Assert.IsTrue(Values.Spare > 0);

    [TestMethod, DynamicData(nameof(Rows))] public void AcceptsRow(int row) => Assert.IsTrue(row >= 0);

    // 基準経路の作業領域では、出力 directory に前の実行の状態が残っていれば失敗する
    [TestMethod]
    public void StartsFromCleanOutput()
    {
        if (!AppContext.BaseDirectory.Contains("/mutation-reference-", StringComparison.Ordinal))
        {
            return;
        }

        var marker = Path.Combine(AppContext.BaseDirectory, "state.marker");
        Assert.IsFalse(File.Exists(marker), "前の実行の出力が残っている");
        File.WriteAllText(marker, "used");
    }
}
EOF

# mode を指定した一回の走行と、基準経路の作業領域での build と native テスト process の記録
run() {
  local mode=$1 out="$output/$1" status=0
  mkdir "$out"
  COHORT_BUILD_LOG="$out/builds.log" COHORT_TEST_LOG="$out/tests.log" dotnet "$cli" run \
    --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
    --mode "$mode" --mutate Values.cs --operators BinaryOperatorMutator --output "$out/run" \
    >"$out/stdout" 2>"$out/stderr" || status=$?
  echo "$status" >"$out/exit"
  # 再編成で増えた行は判定できず Pending に残るので終了は 3
  [[ $status == 3 ]] || { tail -n 40 -- "$out/"{stdout,stderr}; echo "$mode: expected 3, got $status" >&2; return 1; }
  grep -E '/mutation-reference-[^/]+/workspace/Tests$' "$out/builds.log" >"$out/reference-builds" || true
  grep -E '/mutation-reference-[^/]+/workspace/Tests/bin/' "$out/tests.log" >"$out/reference-tests" || true
}

# 判定の共通の検査: 既知の検出・未検出・名簿の変化。前の実行の状態で検出しない
check_verdicts() {
  local report=$1
  jq -e '
    [.files[].mutants[] | select(.engine == "source")] as $mutants | [.testFiles[].tests[]] as $tests |
    ($mutants | length == 3) and
    ($mutants | map(select(.original == "9 + 1")) | length == 1 and .[0].status == "Killed" and
      (.[0].killedBy[0] as $id | $tests | any(.id == $id and (.name | endswith("UsesLimit"))))) and
    ($mutants | map(select(.original == "5 + 1")) | length == 1 and .[0].status == "Survived") and
    ($mutants | map(select(.original == "3 - 1")) | length == 1 and .[0].status == "Pending") and
    ($mutants | all(.sourceEvidence != null)) and
    ([$mutants[] | select(.status == "Killed") | .killedBy[] as $id | $tests[] | select(.id == $id) | .name]
      | all(endswith("StartsFromCleanOutput") | not))
  ' "$report" >/dev/null
  local rows
  rows=$(jq -er '[.files[].mutants[] | select(.original == "3 - 1")][0].sourceEvidence' "$report")
  jq -e '.verdict.reason == "roster-mismatch"' "$(dirname "$report")/$rows" >/dev/null
}

# 各変異の判定記録が参照する元のテストの TRX の、重複を除いた一覧
baseline_reports() {
  local report=$1
  jq -r '.files[].mutants[] | select(.engine == "source") | .sourceEvidence' "$report" |
    while read -r relative; do jq -er '.baseline.reportPath' "$(dirname "$report")/$relative"; done | sort -u
}

run review
review="$output/review/run/reports/mutation-report.json"
check_verdicts "$review"
# 元の build 一回と変異三件、元のテスト一回と変異三件。全て同じ絶対 path の作業領域
[[ $(wc -l <"$output/review/reference-builds") == 4 ]]
[[ $(wc -l <"$output/review/reference-tests") == 4 ]]
[[ $(sort -u "$output/review/reference-builds" | wc -l) == 1 ]]
mapfile -t shared < <(baseline_reports "$review")
[[ ${#shared[@]} == 1 && -s ${shared[0]} && ${shared[0]} == "$output/review/run/reports/"* ]]
[[ $(find "$output/review/run/reports" -path '*/evidence/baseline/results/results.trx' | wc -l) == 1 ]]
echo 'ok: review shares one original build and native test run across three source mutants'

run strict
strict="$output/strict/run/reports/mutation-report.json"
check_verdicts "$strict"
# 変異ごとに元の build と変異の build、元のテストと変異のテスト。作業領域は変異ごとに別
[[ $(wc -l <"$output/strict/reference-builds") == 6 ]]
[[ $(wc -l <"$output/strict/reference-tests") == 6 ]]
[[ $(sort -u "$output/strict/reference-builds" | wc -l) == 3 ]]
mapfile -t separate < <(baseline_reports "$strict")
[[ ${#separate[@]} == 3 ]]
for trx in "${separate[@]}"; do [[ -s $trx ]]; done
echo 'ok: strict rebuilds and reruns the original per source mutant with identical verdicts'
