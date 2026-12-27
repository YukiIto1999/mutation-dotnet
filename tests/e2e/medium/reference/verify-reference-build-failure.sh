#!/usr/bin/env bash
# 変異の build の失敗を、project の方針による source の拒否 (CompileError) と外部の障害 (Unjudged) に分ける実 SDK の検査。
# 方針の拒否は code が CS で始まらない analyzer の診断、障害は CS で始まる位置の無い compiler の診断で作り、code の接頭辞では分けられないことを固定する
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
output=$(realpath -m "${1:-$here/.mutation-output/build-failure}")
# 子 process (build とテスト) ごとの期限の秒数。期限切れはこの検査の対象でないので、混んだ機の build も収まる上限にする
child_timeout=1800
source "$repo/tests/e2e/medium/scratch.sh"
fixture=$(mktemp -d)
discard_on_success "$fixture"
mkdir -p "$output" "$fixture"/{Target,Tests}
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
# 未使用の引数を警告にする方針を二つの file にだけ置く。TreatWarningsAsErrors がこれを error にする
cat > "$fixture/.editorconfig" <<'EOF'
root = true

[Policy.cs]
dotnet_diagnostic.IDE0060.severity = warning
dotnet_code_quality_unused_parameters = all

[Mixed.cs]
dotnet_diagnostic.IDE0060.severity = warning
dotnet_code_quality_unused_parameters = all
EOF
# 元の build では何もしない二つの障害の注入。変異で file の内容が変わった build だけが発火する。
# Faults.cs の `value + 5` を `-` にすると、存在しない参照を compiler へ渡す。
# Mixed.cs の `[value]` を消すと、compiler の外の error を記録して build を続ける
cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild></PropertyGroup>
  <Target Name="InjectMissingReference" BeforeTargets="CoreCompile"
          Condition="'$([System.IO.File]::ReadAllText(`$(MSBuildProjectDirectory)/Faults.cs`).Contains(`value - 5`))' == 'true'">
    <ItemGroup>
      <ReferencePathWithRefAssemblies Include="$(MSBuildProjectDirectory)/missing/Absent.dll" />
    </ItemGroup>
  </Target>
  <Target Name="InjectExternalError" BeforeTargets="CoreCompile"
          Condition="'$([System.IO.File]::ReadAllText(`$(MSBuildProjectDirectory)/Mixed.cs`).Contains(`[value]`))' == 'false'">
    <Error Code="FIXTURE1" Text="external fault beside the policy diagnostic" ContinueOnError="ErrorAndContinue" />
  </Target>
</Project>
EOF
printf '%s\n' 'internal static class Policy { internal static int[] Pack(int value) => [value]; }' > "$fixture/Target/Policy.cs"
printf '%s\n' 'internal static class Mixed { internal static int[] Wrap(int value) => [value]; }' > "$fixture/Target/Mixed.cs"
printf '%s\n' 'public static class Faults { public static int Shift(int value) => value + 5; }' > "$fixture/Target/Faults.cs"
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
cat > "$fixture/Tests/FaultsTests.cs" <<'EOF'
using Xunit;
public sealed class FaultsTests
{
    [Fact] public void ShiftAddsFive() => Assert.Equal(7, Faults.Shift(2));
}
EOF

invoke() {
  local label=$1 expected=$2
  shift 2
  local out="$output/$label"
  mkdir -p "$out"
  local status=0
  dotnet "$cli" reference --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
    --timeout "$child_timeout" --output "$out" "$@" > "$out/stdout" 2> "$out/stderr" || status=$?
  echo "$status" > "$out/exit"
  if [[ "$status" != "$expected" ]]; then
    tail -n 20 -- "$out/"{stdout,stderr}
    echo "$label: expected $expected, got $status" >&2
    return 1
  fi
}

invoke list 0 --list
catalog="$output/list/reference/candidates.json"
key() {
  jq -er --arg document "$1" --arg original "$2" --arg replacement "$3" '
    [.candidates[] | select((.document | endswith($document)) and .original == $original and .replacement == $replacement)]
    | select(length == 1) | .[0].key
  ' "$catalog"
}
policy_key=$(key Policy.cs '[value]' '[]')
mixed_key=$(key Mixed.cs '[value]' '[]')
fault_key=$(key Faults.cs 'value + 5' 'value - 5')

# 方針の拒否: CS で始まらない analyzer の診断だけが、変異した source の行を指す
invoke policy 4 --mutant "$policy_key"
jq -e '
  .verdict.status == "CompileError" and .mutant == null and
  .mutantBuildFailure.stage == "build" and (.mutantBuildFailure.detail | contains("IDE0060"))
' "$output/policy/reference/result.json" >/dev/null

# 外部の障害: CS で始まるが source に位置を持たない参照の欠落
invoke missing-reference 3 --mutant "$fault_key"
jq -e '
  .verdict.status == "Unjudged" and .verdict.reason == "mutant-build-infrastructure" and .mutant == null and
  (.mutantBuildFailure.detail | contains("CS0006"))
' "$output/missing-reference/reference/result.json" >/dev/null

# 混在: 方針の拒否と同じ build に compiler の外の error が一つでもあれば判定しない
invoke mixed 3 --mutant "$mixed_key"
jq -e '
  .verdict.status == "Unjudged" and .verdict.reason == "mutant-build-infrastructure" and .mutant == null and
  (.mutantBuildFailure.detail | contains("FIXTURE1") and contains("IDE0060"))
' "$output/mixed/reference/result.json" >/dev/null

printf '%s\n' 'ok: policy-rejected source is CompileError; missing reference and mixed external error stay unjudged'
