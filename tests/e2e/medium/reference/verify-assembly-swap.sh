#!/usr/bin/env bash
# run の単体ソース経路で、編集で変わる assembly を compiler の検査器が全て書いて配備済みのテスト出力へ差し替え、
# 作業領域も build も使わずに検出・生存・期限切れを判定し、csc の後に中間 assembly を受け取る task がある対象では増分の SDK の build に戻すことを、実 SDK で確かめる。
# 既定の引数と公開の const の編集は対象の参照用の形を変えるので、それを写す利用側とテストの assembly も差し替え、利用側の compile が拒む編集は build せずに CompileError とする
# 増分 build では参照用の形が変わらないので利用側の csc が省かれ、テストの起動は元の build の特定を使う
# データの行を増減させる const の編集は、変異の下で発見したテストの全てを走らせ、増えた行の失敗でも検出し、行が増減しただけなら生存とする
# method の中の const は schemata が注入できず、参照用の assembly にも現れない
# 対象は SDK の regex の generator の出力を持ち、csc はそれを常に pdb に埋め込むので、検査器の出力もそれを再現しないと差し替えられない
# 対象は SHA-1 の checksum の text を足す generator の出力も持ち、csc はその算法を `/checksumalgorithm` (既定は SHA-256) で上書きするので、
# 検査器もそれを再現しないと差し替えられない
# テストは自分の出力の場所から上へ辿って project を探す。差し替えの写しが配備と違う深さにあると、変異と関係なく失敗して検出に見える
# 出力の directory の名前に依るテストは写しで必ず失敗するので、その対象は差し替えずに増分の build で判定する
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
scratch=$(mktemp -d)
discard_on_success "$scratch"
output=$(realpath -m "${1:-$scratch/out}")
mkdir -p "$output"

# 符号化だけを指定した text を足す generator。その text の checksum の算法は SHA-1 で、csc が上書きする
mkdir -p "$scratch/Generator"
cat > "$scratch/Generator/Generator.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Microsoft.CodeAnalysis">
      <HintPath>$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll</HintPath>
    </Reference>
  </ItemGroup>
</Project>
EOF
cat > "$scratch/Generator/MarkerGenerator.cs" <<'EOF'
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

[Generator]
public sealed class MarkerGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(context.CompilationProvider, (output, _) =>
            output.AddSource("Marker.g.cs", SourceText.From("internal static class Marker { public const int Value = 1; }", Encoding.UTF8)));
}
EOF
dotnet build "$scratch/Generator/Generator.csproj" -c Debug --nologo -v:q > "$output/generator.log" 2>&1 || { tail -n 30 "$output/generator.log"; exit 1; }

# 対象と利用側の fixture。$1 は置き場、$2 は対象 project に足す MSBuild の要素
fixture() {
  local root=$1 target_extra=$2
  mkdir -p "$root"/{Target,Client,Tests}
  git -C "$root" init -q
  printf 'bin/\nobj/\n' > "$root/.gitignore"
  cat > "$root/Directory.Build.props" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
EOF
  cp "$scratch/Generator/bin/Debug/net10.0/Generator.dll" "$root/Target/"
  printf '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Analyzer Include="Generator.dll" /></ItemGroup>%s</Project>\n' "$target_extra" \
    > "$root/Target/Target.csproj"
  cat > "$root/Target/Rules.cs" <<'EOF'
public static class Rules
{
    public static int Grade(int score)
    {
        const int pass = 50 + 10;
        return score >= pass ? 1 : 0;
    }

    public static bool HasSpare()
    {
        const int spare = 5 + 1;
        return spare > 0;
    }
}
EOF
  cat > "$root/Target/Loop.cs" <<'EOF'
public static class Loop
{
    public static long Count(long n)
    {
        const long step = 0 + 1;
        long total = 0;
        for (long i = 0; i < n; i += step)
        {
            total++;
        }

        return total;
    }
}
EOF
  cat > "$root/Target/Terms.cs" <<'EOF'
public static class Terms
{
    public const int Days = 4 + 3;

    public const int Seats = 2 + 9;

    public const int Rows = 9 - 7;

    public const int Loose = 8 - 7;

    public static int Fee(int amount, int rate = 6 + 4) => amount - rate;
}
EOF
  cat > "$root/Client/Client.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../Target/Target.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$root/Client/Desk.cs" <<'EOF'
public static class Desk
{
    public const byte Row = Terms.Seats;

    public static int Charge(int amount) => Terms.Fee(amount);
}
EOF
  cat > "$root/Target/Pattern.cs" <<'EOF'
using System.Text.RegularExpressions;
public static partial class Pattern
{
    [GeneratedRegex("^[0-9]+$")]
    public static partial Regex Digits();
}
EOF
  cat > "$root/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Client/Client.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$root/Tests/RuleTests.cs" <<'EOF'
using Xunit;
public sealed class RuleTests
{
    [Fact] public void Grades() => Assert.Equal(0, Rules.Grade(45));
    [Fact] public void Spares() => Assert.True(Rules.HasSpare());
    [Fact] public void Counts() => Assert.Equal(3, Loop.Count(3));
    [Fact] public void Charges() => Assert.Equal(90, Desk.Charge(100));
    [Fact] public void Waits() => Assert.Equal(7, Terms.Days);
    [Fact] public void Finds_its_project() =>
        Assert.True(System.IO.File.Exists(System.IO.Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", "Tests.csproj")));

    public static TheoryData<int> Rows => [.. System.Linq.Enumerable.Range(0, Terms.Rows)];
    [Theory, MemberData(nameof(Rows))] public void Fits(int row) => Assert.True(row < 2);

    public static TheoryData<int> Loose => [.. System.Linq.Enumerable.Range(0, Terms.Loose)];
    [Theory, MemberData(nameof(Loose))] public void Accepts(int row) => Assert.True(row >= 0);
}
EOF
}

# 一回の走行。$1 は名前、残りは追加の引数
run() {
  local name=$1 status=0
  shift
  dotnet "$cli" run --project "$scratch/$name/Target/Target.csproj" --test-project "$scratch/$name/Tests/Tests.csproj" \
    --operators BinaryOperatorMutator --mode strict --output "$output/$name" "$@" > "$output/$name.log" 2>&1 || status=$?
  [[ $status == 0 || $status == 2 || $status == 3 ]] || { tail -n 30 "$output/$name.log"; echo "$name: exit $status" >&2; exit 1; }
}

# 元の式の変異の状態と根拠の報告の schema
verdict() {
  local name=$1 original=$2 reports="$output/$1/reports" evidence
  evidence=$(jq -er --arg original "$original" '[.files[].mutants[] | select(.original == $original)] | select(length == 1) | .[0].sourceEvidence' \
    "$reports/mutation-report.json")
  printf '%s %s\n' "$(jq -r --arg original "$original" '.files[].mutants[] | select(.original == $original) | .status' "$reports/mutation-report.json")" \
    "$(jq -r .schema "$reports/$evidence")"
}

# 元の式の変異で差し替えた、テスト出力に配備された assembly の名前
swapped() {
  local reports="$output/$1/reports"
  jq -r '[.assemblies[] | select(.deployed | length > 0) | .name] | sort | join(" ")' "$reports/$(jq -er --arg original "$2" \
    '.files[].mutants[] | select(.original == $original) | .sourceEvidence' "$reports/mutation-report.json")"
}

fixture "$scratch/swap" ''
run swap
[[ $(verdict swap '50 + 10') == 'Killed mutation-assembly-swap/2' ]]
[[ $(verdict swap '5 + 1') == 'Survived mutation-assembly-swap/2' ]]
[[ $(verdict swap '0 + 1') == 'Timeout mutation-assembly-swap/2' ]]
[[ $(verdict swap '6 + 4') == 'Killed mutation-assembly-swap/2' ]]
[[ $(verdict swap '4 + 3') == 'Killed mutation-assembly-swap/2' ]]
[[ $(verdict swap '2 + 9') == 'CompileError mutation-compiler-probe/1' ]]
[[ $(verdict swap '9 - 7') == 'Killed mutation-assembly-swap/2' ]]
[[ $(verdict swap '8 - 7') == 'Survived mutation-assembly-swap/2' ]]
[[ $(swapped swap '50 + 10') == 'Target.dll' ]]
# csc は参照した assembly の MVID を pdb に、pdb の id を assembly に書くので、参照用の形の変わった対象を参照する assembly は全て変わる
[[ $(swapped swap '6 + 4') == 'Client.dll Target.dll Tests.dll' ]]
[[ $(swapped swap '4 + 3') == 'Client.dll Target.dll Tests.dll' ]]
if find "$output/swap" -name '*.binlog' -path '*source*' | grep -q .; then
  echo 'a swapped mutant still started a source build' >&2
  exit 1
fi
if find "$scratch/swap" -name '*.mutation-*' | grep .; then
  echo 'a copy of the deployed test output was left beside it' >&2
  exit 1
fi
echo 'ok: swapped assemblies settled a kill, a survivor, a timeout, edits reaching dependents, changed theory rows and an edit a dependent rejects, all without a source build'

# csc の後に、写すだけでない task が対象の中間 assembly を受け取る
fixture "$scratch/rewrite" \
  '<Target Name="StampAssembly" AfterTargets="CoreCompile"><Exec Command="echo @(IntermediateAssembly->'"'"'%(FullPath)'"'"')" /></Target>'
run rewrite --mutate Rules.cs
[[ $(verdict rewrite '50 + 10') == 'Killed mutation-reference-result/1' ]]
[[ $(verdict rewrite '5 + 1') == 'Survived mutation-reference-result/1' ]]
echo 'ok: a task receiving the intermediate assembly after csc kept the source build'

# 出力の directory の名前に依るテストは、変異が無くても写しで失敗する
fixture "$scratch/named" ''
cat > "$scratch/named/Tests/PlaceTests.cs" <<'EOF'
using Xunit;
public sealed class PlaceTests
{
    [Fact] public void Runs_in_the_output_of_the_framework() =>
        Assert.Equal("net10.0", new System.IO.DirectoryInfo(System.AppContext.BaseDirectory).Name);
}
EOF
run named --mutate Rules.cs
[[ $(verdict named '50 + 10') == 'Killed mutation-reference-result/1' ]]
[[ $(verdict named '5 + 1') == 'Survived mutation-reference-result/1' ]]
grep -F 'PlaceTests.Runs_in_the_output_of_the_framework' "$output/named.log"
echo 'ok: a test that fails in the copy without any mutant kept the source build and was not counted as a kill'
