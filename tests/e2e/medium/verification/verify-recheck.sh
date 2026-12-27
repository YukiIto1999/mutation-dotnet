#!/usr/bin/env bash
# --recheck が、新規 process で判定し直すと結果が変わる変異を Pending にし、再現する判定は残すことを実 SDK で確かめる。
# Gate.Open は、変異を環境変数で事前に活性化した新規 process の中でだけ結果が変わる。
# 実行の環境に左右される変異の代わりで、証明付き共有実行では生存し、判定し直しでは検出される
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
fixture=$(mktemp -d)
discard_on_success "$fixture"
output=$(realpath -m "${1:-$fixture/out}")
mkdir -p "$fixture"/{Target,Tests} "$output"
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
cat > "$fixture/Target/Gate.cs" <<'EOF'
public static class Gate
{
    public static bool Open() => System.Environment.GetEnvironmentVariable("MUTATION_SWITCH") is null || true;
    public static int Add(int a, int b) => a + b;
}
EOF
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
cat > "$fixture/Tests/GateTests.cs" <<'EOF'
using Xunit;
public sealed class GateTests
{
    [Fact] public void Opens() => Assert.True(Gate.Open());
    [Fact] public void Adds() => Assert.Equal(5, Gate.Add(2, 3));
}
EOF

run() {
  local label=$1; shift
  local status=0
  dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
    --operators BinaryOperatorMutator --output "$output/$label" "$@" > "$output/$label.log" 2>&1 || status=$?
  echo "$status"
}
# Gate.Open は 3 行目、Gate.Add は 4 行目
status() { jq -r --argjson line "$2" '[.files[].mutants[] | select(.location.start.line == $line)] | map(.status) | unique | join(",")' "$output/$1/reports/mutation-report.json"; }

[[ $(run plain) == 0 ]]
[[ $(status plain 3) == Survived && $(status plain 4) == Killed ]]
[[ $(run recheck --recheck) == 3 ]]
report="$output/recheck/reports/mutation-report.json"
jq -e '[.files[].mutants[] | select(.location.start.line == 3)] | length >= 1
  and all(.[]; .status == "Pending" and (.statusReason | contains("not reproducible")))' "$report" >/dev/null
[[ $(status recheck 4) == Killed ]]
jq -e '.run.unjudgedBy.unstable >= 1' "$report" >/dev/null
grep -q '逆順の全名簿で判定し直し' "$output/recheck.log"
echo 'ok: --recheck left the environment-dependent mutant Pending as unstable and kept the reproducible kill'
