#!/usr/bin/env bash
# 増分 build が compile を省いた project の compiler 入力を、前回までの実際の compile の記録との内容の一致で補うことを検査する。
# 無変更の warm、参照先の本体の通常の変更では再 build を起こさず、成果物が強制再 build と一致し、判定が成果物の無い build と一致することを確かめる。
# 大きさが同じで更新時刻が古い public const の変更は、増分 build が利用側まで compile を省くので、記録との不一致から強制再 build へ戻し、判定が成果物の無い build と一致することを確かめる。
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../../../.." && pwd)"
fixture_dir="$repo_root/tests/e2e/medium/verification"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
tree="$work/tree"
mkdir -p "$tree/src/Limits" "$tree/src/Clamp" "$tree/src/Clamp.Tests"
cp "$fixture_dir/Directory.Build.props" "$tree/"
# この fixture を workstation の MSBuild 拡張と無関係に保つ
export ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets=false
export ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false
printf '<Project Sdk="Microsoft.NET.Sdk" />\n' > "$tree/src/Limits/Limits.csproj"
cat > "$tree/src/Limits/Bounds.cs" <<'EOF'
namespace Build.Limits;

public static class Bounds
{
    public const int Max = 10;

    public static int Spare() => 1;
}
EOF
printf '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Limits/Limits.csproj" /></ItemGroup></Project>\n' > "$tree/src/Clamp/Clamp.csproj"
cat > "$tree/src/Clamp/Clamper.cs" <<'EOF'
using Build.Limits;

namespace Build.Clamp;

public static class Clamper
{
    public static int Apply(int value) => value > Bounds.Max ? Bounds.Max : value;
}
EOF
cat > "$tree/src/Clamp.Tests/Clamp.Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <PackageReference Include="Microsoft.CodeCoverage" Version="18.0.1" ExcludeAssets="build;buildTransitive" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="../Clamp/Clamp.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$tree/src/Clamp.Tests/ClamperTests.cs" <<'EOF'
using Build.Clamp;
using Build.Limits;
using Xunit;

namespace Build.Clamp.Tests;

public class ClamperTests
{
    [Fact]
    public void Caps_values_above_the_limit() => Assert.Equal(Bounds.Max, Clamper.Apply(Bounds.Max + 5));

    [Fact]
    public void Keeps_values_below_the_limit() => Assert.Equal(3, Clamper.Apply(3));
}
EOF

fail=0
check() {
  local label="$1" expected="$2" actual="$3"
  if [ "$expected" = "$actual" ]; then
    echo "ok   $label = $actual"
  else
    echo "FAIL $label expected=$expected actual=$actual"
    fail=1
  fi
}

# 成果物の無い同じ内容の写しの走行は写しごとの出力に、作業木の走行は compile の記録を引き継ぐ共有の出力に書く
run_cli() {
  local root="$1" output="$2" name="$3"
  rm -f "$output"/work/*.binlog
  dotnet "$cli" run \
    --project "$root/src/Clamp/Clamp.csproj" \
    --test-project "$root/src/Clamp.Tests/Clamp.Tests.csproj" \
    --output "$output" > "$work/$name.log" 2>&1 \
    || { echo "FAIL run $name"; tail -20 "$work/$name.log"; exit 1; }
  mkdir -p "$work/state-$name"
  cp "$output/reports/mutation-report.json" "$output"/work/*.binlog "$work/state-$name/"
}

run_tree() { run_cli "$tree" "$work/out" "$1"; }

# 成果物の無い同じ内容の写しの走行。全 project を実際に compile する基準
run_reference() {
  local name="$1"
  rm -rf "$work/ref-$name"
  mkdir -p "$work/ref-$name"
  cp -r "$tree/." "$work/ref-$name/"
  rm -rf "$work/ref-$name"/src/*/bin "$work/ref-$name"/src/*/obj
  run_cli "$work/ref-$name" "$work/out-ref-$name" "ref-$name"
}

settled() {
  jq -r '[.files[].mutants[] | "\(.location.start.line):\(.location.start.column) \(.replacement) \(.status)"] | sort | .[]' \
    "$work/state-$1/mutation-report.json"
}

has() { if [ -f "$work/state-$1/$2" ]; then echo present; else echo absent; fi; }

records() { find "$work/out/work/compiler-captures" -name '*.json' 2>/dev/null | wc -l | tr -d ' '; }

# binlog を再生し、CoreCompile を実際に走らせた project の数を数える
compiled() {
  local text="$work/state-$1/build.txt"
  dotnet msbuild "$work/state-$1/build.binlog" -noconlog "-flp:logfile=$text;verbosity=diagnostic" > /dev/null
  grep -c 'Building target "CoreCompile"' "$text" || true
}

# compile の成果物の path と内容 hash。deterministic な compile なので強制再 build と比べられる
outputs() { find "$tree/src" -path '*/obj/Debug/*' -name '*.dll' -print0 | sort -z | xargs -0 sha256sum; }

# 走行が使った成果物と、CLI と同じ入口と構成の強制再 build の成果物の照合
matches_forced() {
  local name="$1"
  outputs > "$work/$name.used"
  dotnet build "$tree/src/Clamp.Tests/Clamp.Tests.csproj" -c Debug --no-incremental --nologo -v:q > "$work/forced-$name.log" 2>&1 \
    || { echo "FAIL forced build $name"; tail -20 "$work/forced-$name.log"; exit 1; }
  if diff "$work/$name.used" <(outputs) > "$work/forced-$name.diff"; then echo same; else cat "$work/forced-$name.diff" >&2; echo different; fi
}

run_tree cold
settled cold > "$work/cold.settled"
check "初回の走行は全 project を compile する" 3 "$(compiled cold)"
check "初回の走行は再 build しない" absent "$(has cold rebuild.binlog)"
check "初回の走行は全 project の compile を記録する" 3 "$(records)"
check "初回の走行の変異は判定される" 1 "$( [ -s "$work/cold.settled" ] && echo 1 || echo 0)"

run_tree warm
check "無変更の warm な走行は compile しない" 0 "$(compiled warm)"
check "無変更の warm な走行は記録で補い再 build しない" absent "$(has warm rebuild.binlog)"
check "無変更の warm な走行の判定は初回と同じ" "" "$(diff "$work/cold.settled" <(settled warm) || true)"
check "無変更の warm な走行の成果物は強制再 build と同じ" same "$(matches_forced warm)"

sed -i 's/Spare() => 1;/Spare() => 2;/' "$tree/src/Limits/Bounds.cs"
run_reference body
run_tree body
check "本体の変更は参照先だけを compile する" 1 "$(compiled body)"
check "本体の変更は利用側を記録で補い再 build しない" absent "$(has body rebuild.binlog)"
check "本体の変更の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-body) <(settled body) || true)"
check "本体の変更の成果物は強制再 build と同じ" same "$(matches_forced body)"

# 大きさを保ち更新時刻を古くした変更は、増分 build が参照先も利用側も compile しない
sed -i 's/Max = 10;/Max = 12;/' "$tree/src/Limits/Bounds.cs"
touch -d '2000-01-01 00:00:00' "$tree/src/Limits/Bounds.cs"
run_reference const
run_tree const
check "古い時刻の public const の変更を増分 build は compile しない" 0 "$(compiled const)"
check "古い時刻の public const の変更は記録と一致せず再 build する" present "$(has const rebuild.binlog)"
check "古い時刻の public const の変更の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-const) <(settled const) || true)"
check "古い時刻の public const の変更の判定は変更前と同じ" "" "$(diff "$work/cold.settled" <(settled const) || true)"

run_tree rewarm
check "再 build の後の warm な走行は compile しない" 0 "$(compiled rewarm)"
check "再 build の後の warm な走行は再 build の記録で補う" absent "$(has rewarm rebuild.binlog)"
check "再 build の後の warm な走行の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-const) <(settled rewarm) || true)"

sed -i 's/Max = 12;/Max = 11;/' "$tree/src/Limits/Bounds.cs"
run_reference normal-const
run_tree normal-const
check "通常の public const の変更は利用側まで compile する" 3 "$(compiled normal-const)"
check "通常の public const の変更は再 build しない" absent "$(has normal-const rebuild.binlog)"
check "通常の public const の変更の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-normal-const) <(settled normal-const) || true)"

# SDK の built-in task でも target 内で追加のファイルを読む場合は記録の対象外
printf 'open scope\n' > "$tree/src/Limits/untracked.txt"
cat > "$tree/src/Limits/Directory.Build.targets" <<'EOF'
<Project>
  <Target Name="ReadUntracked" BeforeTargets="CoreCompile">
    <ReadLinesFromFile File="untracked.txt" />
  </Target>
</Project>
EOF
run_tree custom
run_tree custom-warm
check "未宣言入力を読む target がある warm な走行は記録で補わない" present "$(has custom-warm rebuild.binlog)"
check "未宣言入力を読む target がある場合も判定を保つ" "" "$(diff <(settled ref-normal-const) <(settled custom-warm) || true)"

rm "$tree/src/Limits/Directory.Build.targets"
mkdir -p "$work/Generator"
cp "$tree/Directory.Build.props" "$work/Generator/"
cat > "$work/Generator/Generator.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <Reference Include="Microsoft.CodeAnalysis">
      <HintPath>$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll</HintPath>
    </Reference>
  </ItemGroup>
</Project>
EOF
cat > "$work/Generator/MarkerGenerator.cs" <<'EOF'
using Microsoft.CodeAnalysis;

[Generator]
public sealed class MarkerGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterPostInitializationOutput(
            output => output.AddSource("GeneratedMarker.g.cs", "internal sealed class GeneratedRecordMarker { }"));
}
EOF
dotnet build "$work/Generator/Generator.csproj" -c Debug --nologo -v:q
cp "$work/Generator/bin/Debug/net10.0/Generator.dll" "$tree/src/Limits/"
cat > "$tree/src/Limits/Limits.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <Analyzer Include="Generator.dll" />
  </ItemGroup>
</Project>
EOF
run_tree generator
run_tree generator-warm
check "SDK 外の generator がある warm な走行は記録で補わない" present "$(has generator-warm rebuild.binlog)"
check "SDK 外の generator がある場合も判定を保つ" "" "$(diff <(settled ref-normal-const) <(settled generator-warm) || true)"

exit "$fail"
