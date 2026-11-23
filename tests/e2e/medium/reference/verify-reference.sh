#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
output=$(realpath -m "${1:-$here/.mutation-output}")
mkdir -p "$output"
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir -p "$fixture"/{Inputs,Target,Consumer,Tests}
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
cat > "$fixture/Inputs/Target.props" <<'EOF'
<Project>
  <ItemGroup>
    <Compile Include="$(MSBuildThisFileDirectory)Operands.cs" Link="Operands.cs" />
  </ItemGroup>
</Project>
EOF
printf '%s\n' 'public static class Operands { public const int StartingValue = 9; }' > "$fixture/Inputs/Operands.cs"
cat > "$fixture/Target/Target.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="../Inputs/Target.props" />
</Project>
EOF
cat > "$fixture/Target/Functions.cs" <<'EOF'
public static class Functions
{
    public const int Limit = Operands.StartingValue + 1;
    public static int Transform(int value) => value + 2;
    public static int Unused(int value) => value + 3;
    public static int Available(int value) => value + 4;
}
EOF
cat > "$fixture/Consumer/Consumer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup><ProjectReference Include="../Target/Target.csproj" /></ItemGroup>
</Project>
EOF
printf '%s\n' 'public static class Consumer { public static int Inlined() => Functions.Limit; }' > "$fixture/Consumer/Consumer.cs"
cat > "$fixture/Tests/Tests.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Consumer/Consumer.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$fixture/Tests/ReferenceTests.cs" <<'EOF'
using System;
using Xunit;
public sealed class ReferenceTests
{
    [Fact] public void ConsumerUsesInlinedConst() => Assert.Equal(10, Consumer.Inlined());
    [Fact] public void RuntimeArithmetic() => Assert.Equal(6, Functions.Transform(4));
    [Fact] public void SuiteControl() => Assert.False(Environment.GetEnvironmentVariable("MUTATION_REFERENCE_FAIL_CONTROL") == "1");
    [Fact] public void CrashOnMutatedInput()
    {
        if (Functions.Available(4) != 8) Environment.Exit(23);
    }
}
EOF
source_hash=$(sha256sum "$fixture/Target/Functions.cs")
common=(--project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" --timeout 120)

invoke() {
  local label=$1 expected=$2
  shift 2
  mkdir -p "$output/$label"
  local status=0
  dotnet "$cli" reference "${common[@]}" --output "$output/$label" "$@" \
    >"$output/$label/stdout" 2>"$output/$label/stderr" || status=$?
  echo "$status" >"$output/$label/exit"
  if [[ "$status" != "$expected" ]]; then
    tail -20 "$output/$label/"{stdout,stderr}
    echo "$label: expected $expected, got $status" >&2
    return 1
  fi
}

invoke list 0 --list
catalog="$output/list/reference/candidates.json"
key() {
  jq -er --arg original "$1" --arg patch "$2" \
    '.candidates | map(select(.original == $original and .sourceEdit.text == $patch)) | select(length == 1) | .[0].key' "$catalog"
}
const_key=$(key 'Operands.StartingValue + 1' '-')
runtime_key=$(key 'value + 2' '-')
unused_key=$(key 'value + 3' '-')
crash_key=$(key 'value + 4' '-')
jq -e --arg key "$const_key" '.candidates[] | select(.key == $key) | .schemata.admissible == false' "$catalog" >/dev/null

invoke const 0 --mutant "$const_key"
invoke runtime 0 --mutant "$runtime_key"
for pair in 'const ConsumerUsesInlinedConst' 'runtime RuntimeArithmetic'; do
  read -r label killer <<< "$pair"
  jq -e --arg killer "$killer" '
    .verdict.status == "Killed" and
    (.verdict.killedBy | length == 1 and (.[0].name | endswith($killer))) and
    (.baseline.results | length == 4 and all(.outcome == "Passed")) and
    (.mutant.results | length == 4) and
    (.candidate.sourceEdit.mutatedSpan.line > 0)
  ' "$output/$label/reference/result.json" >/dev/null
done

MUTATION_REFERENCE_FAIL_CONTROL=1 invoke preexisting 3 --mutant "$unused_key"
jq -e '.verdict.reason == "baseline-failures" and .mutant == null' "$output/preexisting/reference/result.json" >/dev/null
invoke crash 3 --mutant "$crash_key"
jq -e '.verdict.status == "Unjudged"' "$output/crash/reference/result.json" >/dev/null
invoke uid-not-supported 1 --mutant "$runtime_key" --test-uid 'not-a-vstest-filter'
grep -q 'Vstest' "$output/uid-not-supported/stderr"
invoke stale-key 1 --mutant "$runtime_key.changed"
grep -q 'select' "$output/stale-key/stderr"
[[ "$source_hash" == "$(sha256sum "$fixture/Target/Functions.cs")" ]]
[[ ! -d "$fixture/Target/obj" && ! -d "$fixture/Tests/bin" ]]
printf 'bin/\nobj/\n' > "$fixture/.gitignore"
set +e
dotnet "$cli" run --project "$fixture/Target/Target.csproj" --test-project "$fixture/Tests/Tests.csproj" \
  --output "$output/hybrid" --ignore-operators MethodBodyNullifier --detection-matrix >"$output/hybrid.log" 2>&1
status=$?
set -e
# Available の変異だけが exit 23。他の変異、とりわけ利用側に埋め込まれた const を巻き添えにしない。
[[ $status == 3 ]] || { cat "$output/hybrid.log"; exit 1; }
jq -e --arg const "$const_key" --arg runtime "$runtime_key" --arg crash "$crash_key" '
  [.files[].mutants[]] as $mutants | [.testFiles[].tests[]] as $tests |
  ($mutants | any(.referenceKey == $runtime and .engine == "schemata" and .status == "Killed")) and
  ($mutants | any(.referenceKey == $crash and .status == "Pending")) and
  ($mutants | map(select(.referenceKey == $const and .engine == "source" and .matrixComplete == true and .status == "Killed")) |
    length == 1 and (.[0].killedBy[0] as $id | $tests | any(.id == $id and (.name | endswith("ConsumerUsesInlinedConst")))))
' "$output/hybrid/reports/mutation-report.json" >/dev/null
echo 'ok: strict run judges consumer-inlined const and runtime expression by their distinct engines'
printf '%s\n' 'ok: const consumer rebuilt, runtime mutant killed, crash and existing failure unjudged, UID and stale key rejected'
