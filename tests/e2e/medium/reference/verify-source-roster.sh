#!/usr/bin/env bash
# 元と単体ビルドのテスト数が同じでも別のテストなら生存にしない
set -euo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=$(realpath "${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}")
work=$(mktemp -d); trap 'rm -rf -- "$work"' EXIT
out=$(realpath -m "${1:-$work/output}"); mkdir -p "$out"
input=$work/input; mkdir -p "$input"; git -C "$input" init -q
printf 'bin/\nobj/\n' > "$input/.gitignore"
base="$repo/tests/e2e/medium/frameworks"
for p in Frameworks.Target Frameworks.Tunit.Tests; do mkdir "$input/$p"; cp "$base/$p/$p.csproj" "$input/$p/"; done
cp "$base/Directory.Build.props" "$input/"
cat > "$input/Directory.Build.targets" <<'XML'
<Project><PropertyGroup Condition="Exists('$(MSBuildThisFileDirectory).git')"><DefineConstants>$(DefineConstants);WITH_WORKTREE</DefineConstants></PropertyGroup></Project>
XML
cat > "$input/Frameworks.Target/Calc.cs" <<'CS'
public static partial class Calc
{
    public const int Limit = 9 + 1;
}
CS
cat > "$input/Frameworks.Target/Calc.Add.cs" <<'CS'
public static partial class Calc
{
    public static int Add(int a, int b) => a + b;
}
CS
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
public class Checks
{
#if WITH_WORKTREE
    [Test] public async Task RequiresLimit() => await Assert.That(Calc.Add(Calc.Limit, 0)).IsEqualTo(10);
#else
    [Test] public async Task Unrelated() => await Assert.That(Calc.Add(4, 0)).IsEqualTo(4);
#endif
}
CS
run() {
  local expected=$2 status=0 dest="$out/$1"; mkdir "$dest"
  dotnet "$cli" run --mode "${4:-strict}" --project "$input/Frameworks.Target/Frameworks.Target.csproj" \
    --test-project "$input/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --mutate "${3:-Calc*.cs}" \
    --operators BinaryOperatorMutator --detection-matrix --output "$dest/run" > "$dest/stdout" 2> "$dest/stderr" || status=$?
  printf '%s\n' "$status" > "$dest/exit"
  [[ $status == "$expected" ]] || { cat "$dest/"{stdout,stderr} >&2; return 1; }
}
for scenario in different different-source; do
  scope='Calc*.cs'
  if [[ $scenario == different-source ]]; then scope=Calc.cs; fi
  run "$scenario" 3 "$scope"
  report="$out/$scenario/run/reports/mutation-report.json"
  row=$(jq -er '[.files[].mutants[]|select(.engine=="source" and .original=="9 + 1")]|select(length==1)|.[0]|select(.status=="Pending")|.sourceEvidence' "$report")
  jq -e '(.run.complete|not) and ([.testFiles[].tests[]|select(.name=="RequiresLimit")]|length)==1' "$report" >/dev/null
  jq -e '.verdict.reason=="worker-baseline-mismatch" and (.mutant|not) and [.baseline.results[].name]==["Unrelated"]' "$(dirname "$report")/$row" >/dev/null
  if [[ $scenario == different-source ]]; then jq -e '[.files[].mutants[].engine]==["source"]' "$report" >/dev/null; fi
done
# 同じ仕組みで両方の build に同じテストを出せば、実際の検出に戻る
cat > "$input/Directory.Build.targets" <<'XML'
<Project><PropertyGroup><DefineConstants>$(DefineConstants);WITH_WORKTREE</DefineConstants></PropertyGroup></Project>
XML
run same 0
report="$out/same/run/reports/mutation-report.json"
row=$(jq -er '[.files[].mutants[]|select(.engine=="source" and .original=="9 + 1")]|select(length==1)|.[0]|select(.status=="Killed" and .matrixComplete)|.sourceEvidence' "$report")
jq -e '[.testFiles[].tests[]] as $tests | [.files[].mutants[]|select(.engine=="source" and .status=="Killed")] as $killed |
  ($tests|length)==1 and ($tests[0].name=="RequiresLimit") and ($killed[0].killedBy==[$tests[0].id])' "$report" >/dev/null
jq -e '[.baseline.results[].name]==["RequiresLimit"] and [.mutant.results[]|select(.outcome=="Failed")|.testId]==[.baseline.results[].testId]' "$(dirname "$report")/$row" >/dev/null
printf '%s\n' 'ok: equally large but different native and worker rosters stayed pending; matching roster identified the killer'

# 元からある UID の失敗があっても変異側で別のテストが増えた走行は同一名簿の検出行列にならない
cat > "$input/Directory.Build.targets" <<'XML'
<Project>
  <PropertyGroup>
    <DefineConstants>$(DefineConstants);WITH_WORKTREE</DefineConstants>
    <DefineConstants Condition="$([System.IO.File]::ReadAllText('$(MSBuildThisFileDirectory)Frameworks.Target/Calc.cs').Contains('9 - 1'))">$(DefineConstants);CHANGED_LIMIT</DefineConstants>
  </PropertyGroup>
</Project>
XML
cat >> "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
#if CHANGED_LIMIT
public class Extra
{
    [Test] public async Task AdditionalCase() => await Assert.That(Calc.Limit).IsEqualTo(8);
}
#endif
CS
run expanded 3
report="$out/expanded/run/reports/mutation-report.json"
row=$(jq -er '[.files[].mutants[]|select(.engine=="source" and .original=="9 + 1")]|select(length==1)|.[0]|
  select(.status=="Pending" and (.matrixComplete!=true) and .killedBy==[])|.sourceEvidence' "$report")
jq -e '.verdict.reason=="roster-mismatch" and [.baseline.results[].name]==["RequiresLimit"] and
  (.baseline.results[0].testId as $original | [.mutant.results[]|select(.outcome=="Failed")|.testId]==[$original]) and
  [.mutant.results[]|select(.outcome=="Passed")|.name]==["AdditionalCase"]' "$(dirname "$report")/$row" >/dev/null
printf '%s\n' 'ok: a known failure with an additional native test did not establish a complete kill'

cat > "$input/Directory.Build.targets" <<'XML'
<Project />
XML
cat >> "$input/Frameworks.Target/Calc.cs" <<'CS'
public static class OtherConstant { public const int Expected = 4 + 1; }
CS
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
public class ReadsLimit { [Test] public async Task SameName() => await Assert.That(Calc.Limit).IsEqualTo(10); }
public class ReadsOther { [Test] public async Task SameName() => await Assert.That(OtherConstant.Expected).IsEqualTo(5); }
CS
for mode in strict review; do
  run "names-$mode" 0 Calc.cs "$mode"
  jq -e '[.testFiles[].tests[]] as $tests | [.files[].mutants[]] as $mutants |
    ($tests|length)==2 and ($tests|map(.name)|unique)==["SameName"] and ($tests|map(.id)|unique|length)==2 and
    ($mutants|length)==2 and all($mutants[]; .engine=="source" and .status=="Killed" and .matrixComplete and (.killedBy|length)==1) and
    all($mutants[]; . as $m | ($m.original|if .=="9 + 1" then "ReadsLimit." elif .=="4 + 1" then "ReadsOther." else error(.) end) as $class |
      any($tests[]; .id==$m.killedBy[0] and (.runtimeId|contains($class))))' "$out/names-$mode/run/reports/mutation-report.json" >/dev/null
done
printf '%s\n' 'ok: each source mutant identified its own native test among equal display names in strict and review'
