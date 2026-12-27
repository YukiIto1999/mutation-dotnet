#!/usr/bin/env bash
# --exclude-test-trait が、条件に一致するテストを対照からも変異の検査からも外し、そのテストだけが殺していた変異を Survived にすることを、
# TUnit (MTP) と xUnit v2 の実 SDK で確かめる。除外なしで保存した判定は、除外ありの --with-baseline に継承されず、同じ条件の再走行には継承される
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
fixture=$(mktemp -d)
discard_on_success "$fixture"
output=$(realpath -m "${1:-$fixture/out}")
mkdir -p "$fixture"/{Target,TunitTests,XunitTests} "$output"
git -C "$fixture" init -q
printf 'bin/\nobj/\n' > "$fixture/.gitignore"
cat > "$fixture/Directory.Build.props" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
EOF
printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk" />' > "$fixture/Target/Target.csproj"
cat > "$fixture/Target/Calc.cs" <<'EOF'
public static class Calc
{
    public static int Add(int a, int b) => a + b;
    public static int Mul(int a, int b) => a * b;
    public static int Sub(int a, int b) => a - b;
    public static int Div(int a, int b) => a / b;
}
EOF
# 除かないテスト Adds は Mul と Sub を通るが結果を見ないので、除いたテストだけが殺す変異は除外ありで Survived になる。
# 除いたテストが走れば印の file を残す。除外なしの走行で残ることも確かめ、印が子 process に届くことを示す
export TRAIT_EXCLUSION_MARKER="$fixture/excluded-ran"
cat > "$fixture/TunitTests/TunitTests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TUnit" Version="1.53.0" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/TunitTests/CalcTests.cs" <<'EOF'
public sealed class CalcTests
{
    private static void Mark() => File.AppendAllText(Environment.GetEnvironmentVariable("TRAIT_EXCLUSION_MARKER")!, "ran\n");

    [Test] public async Task Adds() { _ = Calc.Mul(2, 3) + Calc.Sub(5, 3); await Assert.That(Calc.Add(2, 3)).IsEqualTo(5); }
    [Test, Category("Medium")] public async Task Multiplies() { Mark(); await Assert.That(Calc.Mul(2, 3)).IsEqualTo(6); }
    [Test, Property("Size", "Large")] public async Task Subtracts() { Mark(); await Assert.That(Calc.Sub(5, 3)).IsEqualTo(2); }
    [Test, Property("Size", "Huge")] public async Task Divides() => await Assert.That(Calc.Div(6, 3)).IsEqualTo(2);
}
EOF
cat > "$fixture/XunitTests/XunitTests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/XunitTests/CalcTests.cs" <<'EOF'
using Xunit;
public sealed class CalcTests
{
    private static void Mark() => System.IO.File.AppendAllText(System.Environment.GetEnvironmentVariable("TRAIT_EXCLUSION_MARKER")!, "ran\n");

    [Fact] public void Adds() { _ = Calc.Mul(2, 3) + Calc.Sub(5, 3); Assert.Equal(5, Calc.Add(2, 3)); }
    [Fact, Trait("Category", "Medium")] public void Multiplies() { Mark(); Assert.Equal(6, Calc.Mul(2, 3)); }
    [Fact, Trait("Size", "Large")] public void Subtracts() { Mark(); Assert.Equal(2, Calc.Sub(5, 3)); }
    [Fact, Trait("Size", "Huge")] public void Divides() => Assert.Equal(2, Calc.Div(6, 3));
}
EOF

run() {
  local tests=$1 label=$2; shift 2
  dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/$tests/$tests.csproj" \
    --operators BinaryOperatorMutator --output "$output/$tests" "$@" > "$output/$label.log" 2>&1 || { tail -n 30 "$output/$label.log"; exit 1; }
  cp "$output/$tests/reports/mutation-report.json" "$output/$label.json"
}
# Add は 3 行目、Mul は 4 行目、Sub は 5 行目、Div は 6 行目
status() { jq -r --argjson line "$2" '[.files[].mutants[] | select(.location.start.line == $line)] | map(.status) | unique | join(",")' "$output/$1.json"; }

# TUnit は trait を key 一つの object の列で報告し、Category は value の無い key になる
run TunitTests tunit-all --with-baseline
[[ $(status tunit-all 3) == Killed && $(status tunit-all 4) == Killed && $(status tunit-all 5) == Killed && $(status tunit-all 6) == Killed ]]
[[ -s $TRAIT_EXCLUSION_MARKER ]]
rm -f "$TRAIT_EXCLUSION_MARKER"
# 除外なしの保存は閉包の同一性が違うので、完全一致の再構築にも変異ごとの継承にも使わない
run TunitTests tunit-excluded --with-baseline --exclude-test-trait Medium,Size=Large
grep -q 'テスト 2 件 (trait で 2 件を除外)' "$output/tunit-excluded.log"
grep -q '前回の保存から継承できる判定はない' "$output/tunit-excluded.log"
[[ $(grep -c '前回の保存と生成入力が完全一致' "$output/tunit-excluded.log" || true) == 0 ]]
[[ $(status tunit-excluded 3) == Killed && $(status tunit-excluded 4) == Survived && $(status tunit-excluded 5) == Survived && $(status tunit-excluded 6) == Killed ]]
[[ ! -e $TRAIT_EXCLUSION_MARKER ]]
# 同じ条件の保存は、並べ方が違っても同じ条件として継承し、判定は変わらない
run TunitTests tunit-again --with-baseline --exclude-test-trait Size=Large,Medium
grep -qE '前回の保存から [1-9][0-9]* 件の判定を継承' "$output/tunit-again.log"
[[ $(status tunit-again 4) == Survived && $(status tunit-again 5) == Survived && $(status tunit-again 6) == Killed ]]
[[ ! -e $TRAIT_EXCLUSION_MARKER ]]

run XunitTests xunit-excluded --exclude-test-trait Category=Medium,Size=Large
grep -q 'テスト 2 件 (trait で 2 件を除外)' "$output/xunit-excluded.log"
[[ $(status xunit-excluded 3) == Killed && $(status xunit-excluded 4) == Survived && $(status xunit-excluded 5) == Survived && $(status xunit-excluded 6) == Killed ]]
[[ ! -e $TRAIT_EXCLUSION_MARKER ]]
echo 'ok: --exclude-test-trait kept matching TUnit and xUnit tests out of every run and did not inherit verdicts saved without the exclusion'
