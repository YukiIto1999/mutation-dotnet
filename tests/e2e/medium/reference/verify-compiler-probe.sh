#!/usr/bin/env bash
# run の単体ソース経路で、元の build の csc と同じ Roslyn を読み込んだ検査器が、警告から昇格した compiler の error を
# 作業領域も SDK の build も使わずに CompileError と確定することを、実 SDK で確かめる。
# `text != null` を `text == null` にすると、真の側の `text.Length` が CS8602 になり TreatWarningsAsErrors で error になる
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
scratch=$(mktemp -d)
discard_on_success "$scratch"
# 単体ソース経路は作業木の中の未追跡の出力を入力として扱えないので、既定の出力先は fixture の外に置く
fixture=$scratch/fixture
output=$(realpath -m "${1:-$scratch/out}")
mkdir -p "$fixture"/{Target,Tests}
git -C "$fixture" init -q

cat > "$fixture/Directory.Build.props" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
EOF
printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk" />' > "$fixture/Target/Target.csproj"
printf '%s\n' 'public static class Lookup { public static int Length(string? text) => text != null ? text.Length : 0; }' > "$fixture/Target/Lookup.cs"
cat > "$fixture/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/Tests/LookupTests.cs" <<'EOF'
using Xunit;
public sealed class LookupTests
{
    [Fact] public void Measures() => Assert.Equal(3, Lookup.Length("abc"));
}
EOF

status=0
dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --operators BinaryOperatorMutator --mode strict --output "$output" > "$output.log" 2>&1 || status=$?
[[ $status == 0 || $status == 3 ]] || { tail -n 30 "$output.log"; exit 1; }
reports="$output/reports"
jq -e '[.files[].mutants[] | select(.original == "text != null" and .replacement == "text == null")]
  | length == 1 and .[0].status == "CompileError" and .[0].proof == "probe"' "$reports/mutation-report.json" >/dev/null
evidence=$(jq -r '.files[].mutants[] | select(.original == "text != null") | .sourceEvidence' "$reports/mutation-report.json")
jq -e '.schema == "mutation-compiler-probe/1" and .verdict.status == "CompileError" and
  .verdict.stage == "compiler-probe" and (.verdict.detail | test("Lookup\\.cs\\([0-9]+,[0-9]+\\): error CS8602"))' "$reports/$evidence" >/dev/null
# 検査器が確定した候補だけなら、単体ソースの作業領域を作らず、元の build も変異の build も行わない
if find "$output" -name '*.binlog' -path '*source*' | grep -q .; then
  echo 'the probe-certified mutant still started a source build' >&2
  exit 1
fi
echo 'ok: the compiler probe certified the promoted nullable error without a source build'
