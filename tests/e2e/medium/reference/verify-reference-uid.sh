#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-"$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"}
output=$(realpath -m "${1:-$here/.mutation-output/uid}")
# 子 process (build とテスト) ごとの期限の秒数。期限切れはこの検査の対象でないので、混んだ機の build も収まる上限にする
child_timeout=1800
source "$repo/tests/e2e/medium/scratch.sh"
work=$(mktemp -d)
discard_on_success "$work"
fixture="$work/mstest"
mkdir -p "$output" "$fixture"/{Target,Tests}
git -C "$fixture" init -q

cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
</Project>
EOF
printf '%s\n' 'public static class Calculator { public static int Add(int value) => value + 2; }' > "$fixture/Target/Calculator.cs"
cat > "$fixture/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <EnableMSTestRunner>true</EnableMSTestRunner>
    <NuGetAudit>false</NuGetAudit>
    <AssemblyName Condition="Exists('$(MSBuildProjectDirectory)/obj/native-build.marker')">NextEvaluation</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="MSTest" Version="4.5.1" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
  <Target Name="MarkCompletedBuild" AfterTargets="Build">
    <Touch Files="$(MSBuildProjectDirectory)/obj/native-build.marker" AlwaysCreate="true" />
  </Target>
</Project>
EOF
cat > "$fixture/Tests/CalcTests.cs" <<'EOF'
using Microsoft.VisualStudio.TestTools.UnitTesting;
[assembly: DoNotParallelize]
[TestClass]
public sealed class CalcTests
{
    [TestMethod] public void DetectsReplacement() => Assert.AreEqual(6, Calculator.Add(4));
    [TestMethod] public void AlsoRunsUnfiltered() => Assert.AreEqual(4, Calculator.Add(2));
}
EOF

invoke() {
  local label=$1 expected=$2
  shift 2
  local out="$output/$label"
  mkdir -p "$out"
  local status=0
  dotnet "$cli" reference --project "$project" --test-project "$tests" \
    --timeout "$child_timeout" --output "$out" "$@" > "$out/stdout" 2> "$out/stderr" || status=$?
  echo "$status" > "$out/exit"
  if [[ "$status" != "$expected" ]]; then
    tail -n 20 "$out/"{stdout,stderr}
    echo "$label: expected $expected, got $status" >&2
    return 1
  fi
}

project="$fixture/Target/Target.csproj"
tests="$fixture/Tests/Tests.csproj"
invoke list 0 --list
key=$(jq -er '.candidates[] | select(.original == "value + 2" and .sourceEdit.text == "-") | .key' "$output/list/reference/candidates.json")
invoke full 0 --mutant "$key"
uid=$(jq -er '.baseline.results[] | select(.name | endswith("DetectsReplacement")) | .testId' "$output/full/reference/result.json")
invoke exact 0 --mutant "$key" --test-uid "$uid"
jq -e --arg uid "$uid" '
  .runner.kind == "mtp-app" and .testUids == [$uid] and .verdict.status == "Killed" and
  [.baseline.results[].testId] == [$uid] and [.mutant.results[].testId] == [$uid]
' "$output/exact/reference/result.json" >/dev/null
invoke missing 3 --mutant "$key" --test-uid '11111111-2222-3333-4444-555555555555'
jq -e '.verdict.status == "Unjudged" and (.mutant | not)' "$output/missing/reference/result.json" >/dev/null
printf '%s\n' 'ok: MTP executed exactly the requested GUID UID; missing UID stayed unjudged'

# MSTest は entry assembly からテストを発見する。実行体の直接起動と変異 worker で UID と検出行が一致すること。
dotnet "$cli" run --mode strict --detection-matrix --project "$project" --test-project "$tests" \
  --mutate Calculator.cs --operators BinaryOperatorMutator --output "$output/worker" > "$output/worker.log" 2>&1
jq -e --slurpfile native "$output/full/reference/result.json" '
  ([$native[0].baseline.results[].testId] | sort) as $original |
  ([$native[0].mutant.results[] | select(.outcome=="Failed") | .testId] | sort) as $failed |
  ($original | length)==2 and $failed==$original and .run.complete and
  ([.testFiles[].tests[].runtimeId] | sort)==$original and
  ([.files[].mutants[] | select(.original=="value + 2")] | length==1 and
    .[0].status=="Killed" and .[0].matrixComplete and (.[0].killedBy | sort)==$failed)
' "$output/worker/reports/mutation-report.json" >/dev/null
printf '%s\n' 'ok: MSTest worker discovery and both kills matched the native application UIDs'

# TUnit の UID は GUID として読めない。TRX 拡張を参照しないテスト実行体で、server mode の結果が UID そのものを記録すること
# 表示名が同じ二件を製品の名簿の UID だけで選び分けた、二つの版の TUnit での検出と生存の分岐
tunit() {
  local version=$1
  local root="$work/tunit-$version" label="tunit-$version"
  mkdir -p "$root"/{Target,Tests} "$output/$label"
  printf 'bin/\nobj/\n' > "$root/.gitignore"
  git -C "$root" init -q
  cat > "$root/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
</Project>
EOF
  printf '%s\n' 'public static class Calculator { public static int Add(int value) => value + 2; }' > "$root/Target/Calculator.cs"
  cat > "$root/Tests/Tests.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TUnit.Engine" Version="$version" />
    <PackageReference Include="TUnit.Assertions" Version="$version" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$root/Tests/SharedNameTests.cs" <<'EOF'
public sealed class SharedNameTests
{
    [Test, DisplayName("Shared name")]
    public async Task Detects() => await Assert.That(Calculator.Add(4)).IsEqualTo(6);

    [Test, DisplayName("Shared name")]
    public async Task Tolerates() => await Assert.That(Calculator.Add(0) is 2 or -2).IsTrue();
}
EOF
  project="$root/Target/Target.csproj"
  tests="$root/Tests/Tests.csproj"

  local status=0
  dotnet "$cli" run --project "$project" --test-project "$tests" --ignore-operators MethodBodyNullifier --mode strict \
    --output "$output/$label/run" > "$output/$label/run.log" 2>&1 || status=$?
  if [[ "$status" != 0 ]]; then
    tail -n 40 "$output/$label/run.log"
    echo "$label/run: expected 0, got $status" >&2
    return 1
  fi
  local report="$output/$label/run/reports/mutation-report.json"
  jq -e '
    [.testFiles[].tests[]] | length == 2 and all(.name == "Shared name") and ([.[].runtimeId] | unique | length == 2) and
    all(.runtimeId | type == "string" and
      ((test("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$") or test("^[0-9a-fA-F]{32}$")) | not))
  ' "$report" >/dev/null
  local key killer detecting tolerating
  key=$(jq -er '[.files[].mutants[] | select(.replacement == "value - 2")] | select(length == 1) | .[0] |
    select(.status == "Killed" and (.killedBy | length == 1)) | .referenceKey' "$report")
  killer=$(jq -er '.files[].mutants[] | select(.replacement == "value - 2") | .killedBy[0]' "$report")
  detecting=$(jq -er --arg id "$killer" '[.testFiles[].tests[] | select(.id == $id)] | select(length == 1) | .[0].runtimeId' "$report")
  tolerating=$(jq -er --arg id "$killer" '[.testFiles[].tests[] | select(.id != $id)] | select(length == 1) | .[0].runtimeId' "$report")

  invoke "$label/detects" 0 --mutant "$key" --test-uid "$detecting" --workspace "$work/workspace-$version" --keep-workspace
  local detected="$output/$label/detects/reference/result.json"
  jq -e --arg uid "$detecting" '
    .runner.kind == "mtp-app" and .testUids == [$uid] and .verdict.status == "Killed" and
    [.baseline.results[].name] == ["Shared name"] and [.mutant.results[].testId] == [.baseline.results[].testId] and
    .baseline.results[0].testId == $uid and (.verdict.killedBy | length == 1)
  ' "$detected" >/dev/null
  local deps
  deps=$(jq -er '.runner.targetPath | sub("\\.dll$"; ".deps.json")' "$detected")
  jq -e '.libraries | keys | any(startswith("Microsoft.Testing.Extensions.TrxReport/")) | not' "$deps" >/dev/null

  invoke "$label/tolerates" 2 --mutant "$key" --test-uid "$tolerating"
  jq -e --arg uid "$tolerating" --slurpfile detected "$detected" '
    .runner.kind == "mtp-app" and .testUids == [$uid] and .verdict.status == "Survived" and
    [.baseline.results[].name] == ["Shared name"] and [.mutant.results[].testId] == [.baseline.results[].testId] and
    .baseline.results[0].testId == $uid and .baseline.results[0].testId != $detected[0].baseline.results[0].testId
  ' "$output/$label/tolerates/reference/result.json" >/dev/null
  printf '%s\n' "ok: TUnit $version without a TRX extension matched each non-GUID UID to only its own same-named test"
}

tunit 1.53.0
if [[ $(uname -s) == Linux ]]; then
  (
    export TMPDIR="$work/temporary-directory-for-testing-platform-where-the-default-unix-domain-socket-path-exceeds-the-platform-limit"
    mkdir -p "$TMPDIR"
    XDG_RUNTIME_DIR=$(mktemp -d /tmp/mtp.XXXXXXXX)
    export XDG_RUNTIME_DIR
    trap 'rm -rf -- "$XDG_RUNTIME_DIR"' EXIT
    unset TESTINGPLATFORM_PIPE_DIRECTORY
    tunit 1.76.0
    if compgen -G "$XDG_RUNTIME_DIR/mtp-*" >/dev/null; then
      echo "MTP socket directory survived its run" >&2
      exit 1
    fi
  )
else
  tunit 1.76.0
fi
