#!/usr/bin/env bash
# 変異の build の失敗を、変異による失敗 (CompileError) と外部の障害 (Unjudged) に分ける実 SDK の検査。
# 方針の拒否は code が CS で始まらない analyzer の診断で作り、一度の build の記録だけで CompileError になることを固定する。
# source の行を指さない失敗は、無変異の build を挟んで再現すれば CompileError、一度きりなら再試行の build からの判定、無変異も失敗すれば Unjudged になることを固定する
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
output=$(realpath -m "${1:-$here/.mutation-output/build-failure}")
# 子 process (build とテスト) ごとの期限の秒数。期限切れはこの検査の対象でないので、混んだ機の build も収まる上限にする
child_timeout=1800
source "$repo/tests/e2e/medium/scratch.sh"
scratch=$(mktemp -d)
discard_on_success "$scratch"
fixture=$scratch/fixture
# 障害の印は、作業領域の写し直しで消えないよう fixture の外に置く。MSBuild は環境変数を property として読む
export FAULT_MARKS=$scratch/marks
mkdir -p "$output" "$FAULT_MARKS" "$fixture"/{Target,Tests}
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
# 元の build では何もしない四つの障害の注入。変異で file の内容が変わった build だけが発火する。
# Faults.cs の `value + 5` を `-` にすると、存在しない参照を compiler へ渡す。
# Mixed.cs の `[value]` を消すと、compiler の外の error を記録して build を続ける。
# Once.cs の `value + 6` を `-` にすると、最初の build だけが失敗する。
# Lasting.cs の `value + 7` を `-` にすると、その build から後は無変異の build も失敗する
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
  <Target Name="InjectFaultOnce" BeforeTargets="CoreCompile"
          Condition="'$([System.IO.File]::ReadAllText(`$(MSBuildProjectDirectory)/Once.cs`).Contains(`value - 6`))' == 'true' And !Exists('$(FAULT_MARKS)/once')">
    <Touch Files="$(FAULT_MARKS)/once" AlwaysCreate="true" />
    <Error Code="FIXTURE2" Text="external fault that does not recur" />
  </Target>
  <Target Name="MarkLastingFault" BeforeTargets="InjectLastingFault"
          Condition="'$([System.IO.File]::ReadAllText(`$(MSBuildProjectDirectory)/Lasting.cs`).Contains(`value - 7`))' == 'true'">
    <Touch Files="$(FAULT_MARKS)/lasting" AlwaysCreate="true" />
  </Target>
  <Target Name="InjectLastingFault" BeforeTargets="CoreCompile">
    <Error Condition="Exists('$(FAULT_MARKS)/lasting')" Code="FIXTURE3" Text="external fault that stays" />
  </Target>
</Project>
EOF
printf '%s\n' 'internal static class Policy { internal static int[] Pack(int value) => [value]; }' > "$fixture/Target/Policy.cs"
printf '%s\n' 'internal static class Mixed { internal static int[] Wrap(int value) => [value]; }' > "$fixture/Target/Mixed.cs"
printf '%s\n' 'public static class Faults { public static int Shift(int value) => value + 5; }' > "$fixture/Target/Faults.cs"
printf '%s\n' 'public static class Once { public static int Shift(int value) => value + 6; }' > "$fixture/Target/Once.cs"
printf '%s\n' 'public static class Lasting { public static int Shift(int value) => value + 7; }' > "$fixture/Target/Lasting.cs"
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
    [Fact] public void ShiftAddsSix() => Assert.Equal(8, Once.Shift(2));
    [Fact] public void ShiftAddsSeven() => Assert.Equal(9, Lasting.Shift(2));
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
once_key=$(key Once.cs 'value + 6' 'value - 6')
lasting_key=$(key Lasting.cs 'value + 7' 'value - 7')

# 方針の拒否: CS で始まらない analyzer の診断だけが、変異した source の行を指す
invoke policy 4 --mutant "$policy_key"
jq -e '
  .verdict.status == "CompileError" and .mutant == null and
  .mutantBuildFailure.stage == "build" and (.mutantBuildFailure.detail | contains("IDE0060"))
' "$output/policy/reference/result.json" >/dev/null

# 再現する失敗: source に位置を持たない参照の欠落も、無変異の build が通り変異の build がまた失敗すれば変異による
invoke missing-reference 4 --mutant "$fault_key"
jq -e '
  .verdict.status == "CompileError" and .mutant == null and
  .mutantBuildFailure.stage == "build-reproduced" and (.mutantBuildFailure.detail | contains("CS0006"))
' "$output/missing-reference/reference/result.json" >/dev/null

# 混在: 方針の拒否と同じ build に compiler の外の error があれば、記録だけでは帰属させず、再現を確かめる
invoke mixed 4 --mutant "$mixed_key"
jq -e '
  .verdict.status == "CompileError" and .mutant == null and
  .mutantBuildFailure.stage == "build-reproduced" and
  (.mutantBuildFailure.detail | contains("FIXTURE1") and contains("IDE0060"))
' "$output/mixed/reference/result.json" >/dev/null

# 一度きりの障害: 変異に帰属させず、やり直した build のテストから判定する
invoke once 0 --mutant "$once_key"
[[ -e "$FAULT_MARKS/once" ]]
jq -e '.verdict.status == "Killed" and .mutantBuildFailure == null' "$output/once/reference/result.json" >/dev/null

# 続く障害: 無変異の build も失敗するなら判定しない。印が残るので最後に行う
invoke lasting 3 --mutant "$lasting_key"
jq -e '
  .verdict.status == "Unjudged" and .verdict.reason == "mutant-build-infrastructure" and .mutant == null and
  (.mutantBuildFailure.detail | contains("FIXTURE3"))
' "$output/lasting/reference/result.json" >/dev/null

printf '%s\n' 'ok: source rejections and reproduced failures are CompileError; a one-time fault is judged from the retry; a fault that also stops the original build stays unjudged'
