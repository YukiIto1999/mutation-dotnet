#!/usr/bin/env bash
# 前回の成果物が残る作業木の走行でも、対象の全評価を compiler に通し、判定と成果物が成果物の無い build と一致することを検査する。
# 増分 build は、更新時刻の古い変更と、generator や analyzer が宣言せずに読む file の変更を見つけられない。どちらも古い assembly を測る原因になる。
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../../../.." && pwd)"
fixture_dir="$repo_root/tests/e2e/medium/verification"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"

source "$repo_root/tests/e2e/medium/scratch.sh"
work="$(mktemp -d)"
discard_on_success "$work"
tree="$work/tree"
mkdir -p "$tree/src/Limits" "$tree/src/Clamp/Resources" "$tree/src/Clamp.Tests"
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
# 言語ごとの resource は、同じ project の satellite assembly を別の csc で作らせる
for culture in '' .ja; do
  cat > "$tree/src/Clamp/Resources/Messages$culture.resx" <<EOF
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader>
  <data name="Limit" xml:space="preserve"><value>limit$culture</value></data>
</root>
EOF
done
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

# 走行の判定を行に並べる。変異が一件も無い報告と読めない報告は失敗にする
settled() {
  jq -er '[.files[].mutants[] | "\(.location.start.line):\(.location.start.column) \(.replacement) \(.status)"] | sort
    | if length == 0 then error("no mutants") else .[] end' \
    "$work/state-$1/mutation-report.json" > "$work/$1.verdicts"
}

# 二つの走行の判定の照合
same_verdicts() {
  if ! settled "$1" || ! settled "$2"; then
    echo unreadable
  elif diff "$work/$1.verdicts" "$work/$2.verdicts" >&2; then
    echo same
  else
    echo different
  fi
}

# 走行が残した binlog の数。対象の特定は一回の build だけに基づく
builds() { find "$work/state-$1" -name '*.binlog' | wc -l | tr -d ' '; }

# binlog を再生し、CoreCompile を実際に走らせた評価の数を数える
compiled() {
  local text="$work/state-$1/build.txt"
  dotnet msbuild "$work/state-$1/build.binlog" -noconlog "-flp:logfile=$text;verbosity=diagnostic" > /dev/null
  grep -c 'Building target "CoreCompile"' "$text" || true
}

# compile の成果物の path と内容 hash。deterministic な compile なので強制再 build と比べられる
outputs() { find "$tree/src" -path '*/obj/Debug/*' -name '*.dll' -print0 | sort -z | xargs -0 -r sha256sum; }

# 走行が使った成果物と、CLI と同じ入口と構成の強制再 build の成果物の照合
# 常駐の compiler server は、それを起動した shell の runtime で動き、PDB はその版を記録する。CLI と同じく build server を使わず、compiler の runtime を揃える
matches_forced() {
  local name="$1"
  outputs > "$work/$name.used"
  [ -s "$work/$name.used" ] || { echo "no outputs"; return; }
  dotnet build "$tree/src/Clamp.Tests/Clamp.Tests.csproj" -c Debug --no-incremental --disable-build-servers --nologo -v:q > "$work/forced-$name.log" 2>&1 \
    || { echo "FAIL forced build $name"; tail -20 "$work/forced-$name.log"; exit 1; }
  if diff "$work/$name.used" <(outputs) > "$work/forced-$name.diff"; then echo same; else cat "$work/forced-$name.diff" >&2; echo different; fi
}

# 走行の判定と成果物を、成果物の無い写しと強制再 build に照らす
matches_clean() {
  local name="$1" label="$2"
  check "$label の走行は全評価を compile する" 3 "$(compiled "$name")"
  check "$label の走行は一回だけ build する" 1 "$(builds "$name")"
  check "$label の判定は成果物の無い build と同じ" same "$(same_verdicts "ref-$name" "$name")"
  check "$label の成果物は強制再 build と同じ" same "$(matches_forced "$name")"
}

run_reference cold
run_tree cold
check "言語ごとの resource は satellite assembly になる" 1 "$(find "$tree/src/Clamp/bin" -path '*/ja/Clamp.resources.dll' | wc -l | tr -d ' ')"
matches_clean cold "初回"

run_reference warm
run_tree warm
matches_clean warm "無変更"

# 大きさを保ち更新時刻を古くした変更は、増分 build なら参照先も利用側も compile しない
sed -i 's/Max = 10;/Max = 12;/' "$tree/src/Limits/Bounds.cs"
touch -d '2000-01-01 00:00:00' "$tree/src/Limits/Bounds.cs"
run_reference const
run_tree const
matches_clean const "古い時刻の public const の変更"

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
sed -i 's/public const int Max = 12;/public const int Max = global::GeneratedLimit.Max;/' "$tree/src/Limits/Bounds.cs"
printf '11\n' > "$tree/src/Limits/generator-mode.txt"
run_reference generator
run_tree generator
matches_clean generator "generator の追加"

cp "$tree/src/Limits/bin/Debug/net10.0/Limits.dll" "$work/before-side-input.dll"
printf '12\n' > "$tree/src/Limits/generator-mode.txt"
run_reference generator-side
run_tree generator-side
matches_clean generator-side "generator の未宣言入力だけの変更"
check "generator の未宣言入力だけの変更は assembly を更新する" different "$(
  if cmp -s "$work/before-side-input.dll" "$tree/src/Limits/bin/Debug/net10.0/Limits.dll"; then echo same; else echo different; fi
)"
sed -i 's/public const int Max = global::GeneratedLimit.Max;/public const int Max = 12;/' "$tree/src/Limits/Bounds.cs"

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
printf 'accept\n' > "$tree/src/Limits/analyzer-mode.txt"
run_tree analyzer
check "上流の Debug と Release を含む全評価を compile する" 4 "$(compiled analyzer)"

printf 'reject\n' > "$tree/src/Limits/analyzer-mode.txt"
status=0
invoke_cli "$tree" "$work/out" analyzer-side || status=$?
check "analyzer の未宣言入力だけの変更による診断で走行を中断する" 1 "$status"
check "中断した走行は analyzer の診断を示す" present "$(
  if grep -q 'error CAPTURE001: The analyzer found reject in its side input' "$work/analyzer-side.log"; then echo present; else echo absent; fi
)"

exit "$fail"
