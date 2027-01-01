#!/usr/bin/env bash
# --solution がテスト project とそれが直接参照する solution 内の非テスト project の組を全て検査することを実 SDK で確認
# どのテストからも参照されない project を変異させないことと SARIF に生存した変異を載せることも確認
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
fixture=$(mktemp -d)
discard_on_success "$fixture"
output=$(realpath -m "${1:-$fixture/out}")
git -C "$fixture" init -q
printf 'bin/\nobj/\nout/\nout.*\n' > "$fixture/.gitignore"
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
# Words は二つのテスト project から参照されるので二つの suite の判定を束ねる処理
jq -e '[.run.suiteGroups[] | select(.target | startswith("Words"))] | length == 1 and (.[0].members | length) == 2' "$report" >/dev/null
sarif="$output/run/reports/mutation-report.sarif"
jq -e --slurpfile report "$report" '
  ([$report[0].files[].mutants[] | select(.status == "Survived" or .status == "NoCoverage")] | length) as $undetected
  | $undetected > 0 and .version == "2.1.0" and (.runs[0].results | length) == $undetected
  and all(.runs[0].results[]; .locations[0].physicalLocation.artifactLocation.uriBaseId == "PROJECTROOT")' "$sarif" >/dev/null
echo 'ok: --solution checked every library a test project references, skipped the unreferenced one, and wrote SARIF'

# 変更行の部分集合の走行では変わった .cs を Compile item に持たない対象を build の前に外しその試験 project は build の対象外
mapfile -t repository_variables < <(git rev-parse --local-env-vars)
unset "${repository_variables[@]}"
export GIT_AUTHOR_NAME=fixture GIT_AUTHOR_EMAIL=fixture@example.invalid
export GIT_COMMITTER_NAME=fixture GIT_COMMITTER_EMAIL=fixture@example.invalid
# binlog の再生の文言を作業機の言語設定によらず英語に固定
export DOTNET_CLI_UI_LANGUAGE=en
git -C "$fixture" add -A
base=$(git -C "$fixture" commit-tree -m base "$(git -C "$fixture" write-tree)")
sed -i 's/a - b/b - a/' "$fixture/Arith/Arith.cs"
dotnet "$cli" run --solution "$fixture/Sample.slnx" --since "$base" --changed-lines --keep-work --output "$output/scoped" \
  > "$output.scoped.log" 2>&1 || { tail -n 30 "$output.scoped.log"; exit 1; }
scoped="$output/scoped/reports/mutation-report.json"
jq -e '(.files | keys | map(split("/")[-1])) == ["Arith.cs"] and ([.files[].mutants[]] | length > 0)
  and ([.run.emptyTargets[] | select(.target | startswith("Words"))] | length > 0 and all(.reason == "no-changed-source" and (.built | not)))
  and ([.run.emptyTargets[] | select(.target | startswith("Arith"))] | length == 0)' "$scoped" >/dev/null
grep -q '^Words.* build せず  no-changed-source' "$output.scoped.log"
replayed="$output/scoped.build.txt"
dotnet msbuild "$output/scoped/work/build.binlog" -noconlog "-flp:logfile=$replayed;verbosity=diagnostic" > /dev/null
# 先の走行が同じ場所へ build した後なので compile の要否でなく project が build に入ったかで比較
grep -q 'Arith.Tests/Arith.Tests.csproj' "$replayed"
if grep -q 'Words.Tests/Words.Tests.csproj' "$replayed"; then echo 'FAIL: the unbuilt target still built Words.Tests'; exit 1; fi
echo 'ok: --changed-lines left the target without a changed source unbuilt and reported why'

# P の置き場の外にある共有の入力だけの変更はどの対象の Compile item にも当たらず build せずに変異の無い走行で終了
git -C "$fixture" add -A
shared_base=$(git -C "$fixture" commit-tree -p "$base" -m shared-base "$(git -C "$fixture" write-tree)")
sed -i 's|<PropertyGroup>|<!-- shared input changed -->\n  <PropertyGroup>|' "$fixture/Directory.Build.props"
dotnet "$cli" run --solution "$fixture/Sample.slnx" --since "$shared_base" --changed-lines --keep-work --output "$output/shared" \
  > "$output.shared.log" 2>&1 || { tail -n 30 "$output.shared.log"; exit 1; }
shared="$output/shared/reports/mutation-report.json"
jq -e '([.files[].mutants[]] | length) == 0 and .run.state == "completed"
  and ([.run.emptyTargets[].reason] | length > 0 and all(. == "no-changed-source"))' "$shared" >/dev/null
[[ ! -e "$output/shared/work/build.binlog" ]]
echo 'ok: a shared-input-only --changed-lines run built nothing and ended with no mutants'
