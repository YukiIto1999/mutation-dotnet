#!/usr/bin/env bash
# --solution が、テスト project と、それが直接参照する solution 内の非テスト project の組を全て検査し、
# どのテストからも参照されない project を変異させないことと、SARIF に生存した変異を載せることを実 SDK で確かめる
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
output=$(realpath -m "${1:-$fixture/out}")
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
library() {
  mkdir -p "$fixture/$1"
  printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk" />' > "$fixture/$1/$1.csproj"
  printf '%s\n' "$2" > "$fixture/$1/$3"
}
suite() {
  local name=$1; shift
  mkdir -p "$fixture/$name"
  {
    printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk">' '  <ItemGroup>' \
      '    <PackageReference Include="xunit" Version="2.9.3" />' \
      '    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />' \
      '    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />'
    for reference in "$@"; do printf '    <ProjectReference Include="../%s/%s.csproj" />\n' "$reference" "$reference"; done
    printf '%s\n' '  </ItemGroup>' '</Project>'
  } > "$fixture/$name/$name.csproj"
}
library Arith 'public static class Arith { public static int Add(int a, int b) => a + b; public static int Sub(int a, int b) => a - b; }' Arith.cs
library Words 'public static class Words { public static string Shout(string s) => s.ToUpperInvariant() + "!"; }' Words.cs
library Tools 'public static class Tools { public static int Twice(int a) => a * 2; }' Tools.cs
suite Arith.Tests Arith Words
cat > "$fixture/Arith.Tests/ArithTests.cs" <<'EOF'
using Xunit;
public sealed class ArithTests
{
    [Fact] public void Adds() => Assert.Equal(5, Arith.Add(2, 3));
    [Fact] public void Shouts() => Assert.StartsWith("HI", Words.Shout("hi"));
}
EOF
suite Words.Tests Words
cat > "$fixture/Words.Tests/WordsTests.cs" <<'EOF'
using Xunit;
public sealed class WordsTests
{
    [Fact] public void Uppercases() => Assert.Equal("HEY!", Words.Shout("hey"));
}
EOF
(cd "$fixture" && dotnet new sln -n Sample --format slnx -o . > /dev/null \
  && dotnet sln Sample.slnx add Arith/Arith.csproj Words/Words.csproj Tools/Tools.csproj Arith.Tests/Arith.Tests.csproj Words.Tests/Words.Tests.csproj > /dev/null)

status=0
dotnet "$cli" run --solution "$fixture/Sample.slnx" --project "$fixture/Arith/Arith.csproj" --output "$output/rejected" > "$output.rejected.log" 2>&1 || status=$?
[[ $status == 1 ]] && grep -q -- '--solution' "$output.rejected.log"

dotnet "$cli" run --solution "$fixture/Sample.slnx" --output "$output/run" > "$output.log" 2>&1 || { tail -n 30 "$output.log"; exit 1; }
report="$output/run/reports/mutation-report.json"
jq -e '(.files | keys | map(split("/")[-1]) | sort) == ["Arith.cs", "Words.cs"]
  and ([.files[].mutants[]] | length > 0)' "$report" >/dev/null
# Words は二つのテスト project から参照されるので、二つの suite の判定を束ねる
jq -e '[.run.suiteGroups[] | select(.target | startswith("Words"))] | length == 1 and (.[0].members | length) == 2' "$report" >/dev/null
sarif="$output/run/reports/mutation-report.sarif"
jq -e --slurpfile report "$report" '
  ([$report[0].files[].mutants[] | select(.status == "Survived" or .status == "NoCoverage")] | length) as $undetected
  | $undetected > 0 and .version == "2.1.0" and (.runs[0].results | length) == $undetected
  and all(.runs[0].results[]; .locations[0].physicalLocation.artifactLocation.uriBaseId == "PROJECTROOT")' "$sarif" >/dev/null
echo 'ok: --solution checked every library a test project references, skipped the unreferenced one, and wrote SARIF'
