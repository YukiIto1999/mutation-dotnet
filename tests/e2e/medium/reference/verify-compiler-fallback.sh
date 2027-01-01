#!/usr/bin/env bash
# run の単体ソース経路で検査器が読み込むのは元の build の csc と同じ Roslyn と analyzer
# 検査器が analyzer の error を CompileError と確定することを実 SDK で確認
# csc より前の task が文書を読む場合は検査器を使わず通常の SDK の build に戻すことも確認
# Mixed.cs の `[value]` を消すと csc より前に Mixed.cs を読む task の後で compiler の外の error が発生
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
scratch=$(mktemp -d)
discard_on_success "$scratch"
# 単体ソース経路は作業木の中の未追跡の出力を入力として扱えないので既定の出力先は fixture の外
fixture=$scratch/fixture
output=$(realpath -m "${1:-$scratch/out}")
mkdir -p "$fixture"/{Target,Tests}
git -C "$fixture" init -q

cat > "$fixture/Directory.Build.props" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
EOF
cat > "$fixture/.editorconfig" <<'EOF'
root = true

[{Policy.cs,Mixed.cs}]
dotnet_diagnostic.IDE0060.severity = warning
dotnet_code_quality_unused_parameters = all
EOF
cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild></PropertyGroup>
  <Target Name="InjectExternalError" BeforeTargets="CoreCompile">
    <ReadLinesFromFile File="Mixed.cs"><Output TaskParameter="Lines" ItemName="MixedLines" /></ReadLinesFromFile>
    <PropertyGroup><MixedText>@(MixedLines)</MixedText></PropertyGroup>
    <Error Code="FIXTURE1" Text="external fault beside the policy diagnostic" ContinueOnError="ErrorAndContinue"
           Condition="!$(MixedText.Contains('[value]'))" />
  </Target>
</Project>
EOF
printf '%s\n' 'public static class Policy { public static int[] Pack(int value) => [value]; }' > "$fixture/Target/Policy.cs"
printf '%s\n' 'public static class Mixed { public static int[] Wrap(int value) => [value]; }' > "$fixture/Target/Mixed.cs"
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
cat > "$fixture/Tests/PackTests.cs" <<'EOF'
using Xunit;
public sealed class PackTests
{
    [Fact] public void Packs() => Assert.Equal([2], Policy.Pack(2));
    [Fact] public void Wraps() => Assert.Equal([3], Mixed.Wrap(3));
}
EOF

status=0
dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --mode strict --output "$output" > "$output.log" 2>&1 || status=$?
[[ $status == 0 ]] || { tail -n 30 "$output.log"; exit 1; }
reports="$output/reports"
result() { jq -r --arg file "$1" '.files | to_entries[] | select(.key | endswith($file)) | .value.mutants[]
  | select(.original == "[value]" and .replacement == "[]") | .sourceEvidence' "$reports/mutation-report.json"; }

policy=$(result Policy.cs)
jq -e '.schema == "mutation-compiler-probe/1" and .verdict.status == "CompileError" and
  .verdict.stage == "compiler-probe" and (.verdict.detail | contains("IDE0060"))' "$reports/$policy" >/dev/null
mixed=$(result Mixed.cs)
jq -e '.schema != "mutation-compiler-probe/1" and .verdict.status == "CompileError" and .mutant == null and
  .mutantBuildFailure.stage == "build-reproduced" and (.mutantBuildFailure.detail | contains("FIXTURE1"))' "$reports/$mixed" >/dev/null
jq -e --arg file Mixed.cs '.files | to_entries[] | select(.key | endswith($file)) | .value.mutants[]
  | select(.original == "[value]" and .replacement == "[]") | .statusReason | contains("compiler probe unavailable (ReadLinesFromFile")' \
  "$reports/mutation-report.json" >/dev/null
echo 'ok: the compiler probe settled the analyzer rejection; a task reading the document kept the SDK build'
