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
# compile の数を数える binlog の再生の文言を作業機の言語設定によらず英語に固定
export DOTNET_CLI_UI_LANGUAGE=en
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
    <PackageReference Include="xunit.core" Version="2.9.3" />
    <PackageReference Include="xunit.assert" Version="2.9.3" />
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

invoke_cli() {
  local root="$1" output="$2" name="$3"
  rm -f "$output"/work/*.binlog
  dotnet "$cli" run \
    --project "$root/src/Clamp/Clamp.csproj" \
    --test-project "$root/src/Clamp.Tests/Clamp.Tests.csproj" \
    --output "$output" --keep-work > "$work/$name.log" 2>&1
}

# 成果物の無い写しとは別に作業木の走行間で compile の記録を共有
run_cli() {
  local root="$1" output="$2" name="$3"
  invoke_cli "$root" "$output" "$name" \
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

retried() { if [ -f "$work/state-$1/refresh.binlog" ]; then echo present; else has "$1" rebuild.binlog; fi; }

records() { find "$work/out/work/compiler-captures" -name '*.json' 2>/dev/null | wc -l | tr -d ' '; }

# binlog を再生し、CoreCompile を実際に走らせた project の数を数える
compiled() {
  local text="$work/state-$1/${2:-build}.txt"
  dotnet msbuild "$work/state-$1/${2:-build}.binlog" -noconlog "-flp:logfile=$text;verbosity=diagnostic" > /dev/null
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
check "初回の走行は再 build しない" absent "$(retried cold)"
check "初回の走行は全 project の compile を記録する" 3 "$(records)"
check "初回の走行の変異は判定される" 1 "$( [ -s "$work/cold.settled" ] && echo 1 || echo 0)"

run_tree warm
check "無変更の warm な走行は compile しない" 0 "$(compiled warm)"
check "無変更の warm な走行は記録で補い再 build しない" absent "$(retried warm)"
check "無変更の warm な走行の判定は初回と同じ" "" "$(diff "$work/cold.settled" <(settled warm) || true)"
check "無変更の warm な走行の成果物は強制再 build と同じ" same "$(matches_forced warm)"

sed -i 's/Spare() => 1;/Spare() => 2;/' "$tree/src/Limits/Bounds.cs"
run_reference body
run_tree body
check "本体の変更は参照先だけを compile する" 1 "$(compiled body)"
check "本体の変更は利用側を記録で補い再 build しない" absent "$(retried body)"
check "本体の変更の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-body) <(settled body) || true)"
check "本体の変更の成果物は強制再 build と同じ" same "$(matches_forced body)"

# 大きさを保ち更新時刻を古くした変更は、増分 build が参照先も利用側も compile しない
sed -i 's/Max = 10;/Max = 12;/' "$tree/src/Limits/Bounds.cs"
touch -d '2000-01-01 00:00:00' "$tree/src/Limits/Bounds.cs"
run_reference const
run_tree const
check "古い時刻の public const の変更を増分 build は compile しない" 0 "$(compiled const)"
check "古い時刻の public const の変更は記録と一致せず SDK が対象を再 compile する" present "$(has const refresh.binlog)"
check "古い時刻の public const の変更の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-const) <(settled const) || true)"
check "古い時刻の public const の変更の判定は変更前と同じ" "" "$(diff "$work/cold.settled" <(settled const) || true)"

run_tree rewarm
check "再 build の後の warm な走行は compile しない" 0 "$(compiled rewarm)"
check "再 build の後の warm な走行は再 build の記録で補う" absent "$(retried rewarm)"
check "再 build の後の warm な走行の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-const) <(settled rewarm) || true)"

sed -i 's/Max = 12;/Max = 11;/' "$tree/src/Limits/Bounds.cs"
run_reference normal-const
run_tree normal-const
check "通常の public const の変更は利用側まで compile する" 3 "$(compiled normal-const)"
check "通常の public const の変更は再 build しない" absent "$(retried normal-const)"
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
analyzer_project() {
  local name="$1"
  mkdir -p "$work/$name"
  cp "$tree/Directory.Build.props" "$work/$name/"
  cat > "$work/$name/$name.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <Reference Include="Microsoft.CodeAnalysis">
      <HintPath>$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll</HintPath>
    </Reference>
  </ItemGroup>
</Project>
EOF
}

analyzer_project Generator
cat > "$work/Generator/MarkerGenerator.cs" <<'EOF'
using Microsoft.CodeAnalysis;

[Generator]
public sealed class MarkerGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(context.CompilationProvider, (output, compilation) =>
        {
            var file = compilation.SyntaxTrees.Single(tree => Path.GetFileName(tree.FilePath) == "Bounds.cs").FilePath;
            var value = File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "generator-mode.txt")).Trim();
            output.AddSource("GeneratedLimit.g.cs", $"internal static class GeneratedLimit {{ public const int Max = {value}; }}");
        });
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
sed -i 's/public const int Max = 11;/public const int Max = global::GeneratedLimit.Max;/' "$tree/src/Limits/Bounds.cs"
printf '11\n' > "$tree/src/Limits/generator-mode.txt"
mkdir -p "$tree/src/Sibling"
printf '<Project Sdk="Microsoft.NET.Sdk" />\n' > "$tree/src/Sibling/Sibling.csproj"
printf 'public sealed class Unrelated { }\n' > "$tree/src/Sibling/Unrelated.cs"
sed -i '/<ProjectReference Include="..\/Clamp\/Clamp.csproj" \/>/a\    <ProjectReference Include="../Sibling/Sibling.csproj" />' \
  "$tree/src/Clamp.Tests/Clamp.Tests.csproj"
run_tree generator
run_tree generator-warm
check "SDK 外の generator がある評価を SDK の限定 build で取り直す" present "$(has generator-warm refresh.binlog)"
check "限定 build の後に全 graph の再 build をしない" absent "$(has generator-warm rebuild.binlog)"
check "SDK 外の generator がある場合も判定を保つ" "" "$(diff <(settled ref-normal-const) <(settled generator-warm) || true)"
check "generator の再 build は証明済みの兄弟 project を compile しない" absent "$(
  compiled generator-warm refresh >/dev/null
  if grep -E 'csc(\.dll|\.exe)?[" ].*Unrelated\.cs' "$work/state-generator-warm/refresh.txt" >/dev/null; then echo present; else echo absent; fi
)"
check "限定した再 build の compiler は generator を実行する" present "$(
  if grep -E 'csc(\.dll|\.exe)?[" ].*Generator\.dll.*Bounds\.cs' "$work/state-generator-warm/refresh.txt" >/dev/null; then echo present; else echo absent; fi
)"

cp "$tree/src/Limits/bin/Debug/net10.0/Limits.dll" "$work/before-side-input.dll"
printf '12\n' > "$tree/src/Limits/generator-mode.txt"
run_reference generator-side
run_tree generator-side
check "generator の未宣言入力だけの変更を最初の増分 build は compile しない" 0 "$(compiled generator-side)"
check "限定 build は未宣言入力に応じて assembly を更新する" different "$(
  if cmp -s "$work/before-side-input.dll" "$tree/src/Limits/bin/Debug/net10.0/Limits.dll"; then echo same; else echo different; fi
)"
check "未宣言入力の変更後の成果物は強制再 build と同じ" same "$(matches_forced generator-side)"
check "未宣言入力の変更後の判定は成果物の無い build と同じ" "" "$(diff <(settled ref-generator-side) <(settled generator-side) || true)"
sed -i 's/public const int Max = global::GeneratedLimit.Max;/public const int Max = 11;/' "$tree/src/Limits/Bounds.cs"

analyzer_project SideInputAnalyzer
cat > "$work/SideInputAnalyzer/SideInputAnalyzer.cs" <<'EOF'
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SideInputAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = new(
        "CAPTURE001", "Build input rejected", "The analyzer found reject in its side input",
        "BuildInputs", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(tree =>
        {
            if (Path.GetFileName(tree.Tree.FilePath) == "Bounds.cs"
                && File.ReadAllText(Path.Combine(Path.GetDirectoryName(tree.Tree.FilePath)!, "analyzer-mode.txt")).Trim() == "reject")
            {
                tree.ReportDiagnostic(Diagnostic.Create(Rule, Location.None));
            }
        });
    }
}
EOF
dotnet build "$work/SideInputAnalyzer/SideInputAnalyzer.csproj" -c Debug --nologo -v:q
cp "$work/SideInputAnalyzer/bin/Debug/net10.0/SideInputAnalyzer.dll" "$tree/src/Limits/"
cat > "$tree/src/Limits/Limits.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <Analyzer Include="SideInputAnalyzer.dll" Condition="'$(Configuration)' == 'Release'" />
  </ItemGroup>
</Project>
EOF
sed -i '/<ProjectReference Include="..\/Clamp\/Clamp.csproj" \/>/a\    <ProjectReference Include="../Limits/Limits.csproj" AdditionalProperties="Configuration=Release" ReferenceOutputAssembly="false" />' \
  "$tree/src/Clamp.Tests/Clamp.Tests.csproj"
rm -rf "$tree"/src/*/bin "$tree"/src/*/obj
printf 'accept\n' > "$tree/src/Limits/analyzer-mode.txt"
run_tree analyzer
check "初回は兄弟 project と上流の Debug と Release を含む全評価を compile する" 5 "$(compiled analyzer)"
check "初回は外部 analyzer のない評価だけを記録する" 4 "$(records)"

printf 'reject\n' > "$tree/src/Limits/analyzer-mode.txt"
status=0
invoke_cli "$tree" "$work/out" analyzer-changed || status=$?
mkdir -p "$work/state-analyzer-changed"
cp "$work/out"/work/*.binlog "$work/state-analyzer-changed/"
check "analyzer の未宣言入力だけの変更を増分 build は compile しない" 0 "$(compiled analyzer-changed)"
check "同じ上流 project の Debug の記録で Release の欠落を補わず再 build する" present "$(has analyzer-changed refresh.binlog)"
check "上流の analyzer の診断で走行を中断する" 1 "$status"
check "再 build は変更した未宣言入力の診断を出す" present "$(
  if grep -q 'error CAPTURE001: The analyzer found reject in its side input' "$work/analyzer-changed.log"; then echo present; else echo absent; fi
)"

exit "$fail"
