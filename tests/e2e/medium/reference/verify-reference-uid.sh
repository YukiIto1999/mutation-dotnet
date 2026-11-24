#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
output=$(realpath -m "${1:-$here/.mutation-output/uid}")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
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
    <PackageReference Include="Microsoft.Testing.Extensions.TrxReport" Version="2.5.1" />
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
  dotnet "$cli" reference --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
    --timeout 120 --output "$out" "$@" > "$out/stdout" 2> "$out/stderr" || status=$?
  echo "$status" > "$out/exit"
  if [[ "$status" != "$expected" ]]; then
    tail -n 20 "$out/"{stdout,stderr}
    echo "$label: expected $expected, got $status" >&2
    return 1
  fi
}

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
