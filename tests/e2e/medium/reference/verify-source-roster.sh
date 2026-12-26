#!/usr/bin/env bash
# 単体ビルドの元のテストが配備済みの元のテストと別なら判定せず、一致すれば検出したテストを元の UID で報告する
# 対象は csc の後に中間 assembly を受け取る task を持つので、assembly を差し替えずに単体ビルドで判定する
set -euo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
cli=$(realpath "${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}")
source "$repo/tests/e2e/medium/scratch.sh"
work=$(mktemp -d); discard_on_success "$work"
out=$(realpath -m "${1:-$work/output}"); mkdir -p "$out"
input=$work/input; mkdir -p "$input"; git -C "$input" init -q
printf 'bin/\nobj/\n' > "$input/.gitignore"
base="$repo/tests/e2e/medium/frameworks"
for p in Frameworks.Target Frameworks.Tunit.Tests; do mkdir "$input/$p"; cp "$base/$p/$p.csproj" "$input/$p/"; done
cp "$base/Directory.Build.props" "$input/"
stamp='<Target Name="StampAssembly" AfterTargets="CoreCompile"><Exec Command="echo @(IntermediateAssembly)" \/><\/Target>'
sed "s/<\/Project>/$stamp<\/Project>/" "$base/Frameworks.Target/Frameworks.Target.csproj" > "$input/Frameworks.Target/Frameworks.Target.csproj"
grep -q StampAssembly "$input/Frameworks.Target/Frameworks.Target.csproj"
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
# 単体ビルドの記録の置き場。配備済みのテストの対照の分は除く。置き場ごと無ければ、単体ビルドは一件も始まっていない
source_builds() {
  local records="$out/$1/run/reports/source"
  [[ ! -d $records ]] || find "$records" -mindepth 2 -maxdepth 2 ! -name original
}
for scenario in different different-source; do
  scope='Calc*.cs'
  if [[ $scenario == different-source ]]; then scope=Calc.cs; fi
  run "$scenario" 3 "$scope"
  report="$out/$scenario/run/reports/mutation-report.json"
  # 単体ソースだけなら worker を通さず、配備済みのテストの native 名簿と照合する
  reason=worker-baseline-mismatch
  if [[ $scenario == different-source ]]; then reason=deployed-baseline-mismatch; fi
  row=$(jq -er '[.files[].mutants[]|select(.engine=="source" and .original=="9 + 1")]|select(length==1)|.[0]|select(.status=="Pending")|.sourceEvidence' "$report")
  jq -e '(.run.complete|not) and ([.testFiles[].tests[]|select(.name=="RequiresLimit")]|length)==1' "$report" >/dev/null
  jq -e --arg reason "$reason" '.verdict.reason==$reason and (.mutant|not) and [.baseline.results[].name]==["Unrelated"]' "$(dirname "$report")/$row" >/dev/null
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

# 変異側で別のテストが増えても、元からある UID の失敗を検出とし、元の名簿の行列は完了する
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
run expanded 0
report="$out/expanded/run/reports/mutation-report.json"
row=$(jq -er '[.files[].mutants[]|select(.engine=="source" and .original=="9 + 1")]|select(length==1)|.[0]|
  select(.status=="Killed" and .matrixComplete and (.killedBy|length)==1)|.sourceEvidence' "$report")
jq -e '[.verdict.killedBy[].name]==["RequiresLimit"] and [.baseline.results[].name]==["RequiresLimit"] and
  (.baseline.results[0].testId as $original | [.mutant.results[]|select(.outcome=="Failed")|.testId]==[$original]) and
  [.mutant.results[]|select(.outcome=="Passed")|.name]==["AdditionalCase"]' "$(dirname "$report")/$row" >/dev/null
printf '%s\n' 'ok: a known failure killed the mutant although the mutant added a passing test'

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
  report="$out/names-$mode/run/reports/mutation-report.json"
  jq -e '[.testFiles[].tests[]] as $tests | [.files[].mutants[]] as $mutants |
    ($tests|length)==2 and ($tests|map(.name)|unique)==["SameName"] and ($tests|map(.id)|unique|length)==2 and
    all($tests[]; .id==.runtimeId) and
    ($mutants|length)==2 and all($mutants[]; .engine=="source" and .status=="Killed" and .matrixComplete and (.killedBy|length)==1) and
    ($mutants|map(.killedBy[0])|unique|length)==2' "$report" >/dev/null
  # 同じ表示名でも、検出したテストを replay に渡せる元の UID で報告する
  for pair in '9 + 1:ReadsLimit' '4 + 1:ReadsOther'; do
    mutant=$(jq -c --arg original "${pair%%:*}" '[.files[].mutants[]|select(.original==$original)]|select(length==1)|.[0]' "$report")
    runtime=$(jq -er --argjson m "$mutant" '[.testFiles[].tests[]|select(.id==$m.killedBy[0])]|select(length==1)|.[0].runtimeId' "$report")
    [[ $runtime == *"${pair#*:}."* ]]
  done
done
printf '%s\n' 'ok: each source mutant identified its own native test among equal display names in strict and review'

# 単体ソースだけの対象は worker が実行できないテストでも、配備済みのテストの native 対照で判定する
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
public class Checks
{
    [Test] public async Task RequiresLimit() => await Assert.That(Calc.Add(Calc.Limit, 0)).IsEqualTo(10);
    [Test] public async Task ReadsOther() => await Assert.That(OtherConstant.Expected).IsEqualTo(5);
    [Test] public async Task OutsideWorker() =>
        await Assert.That(AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "Mutation.Worker")).IsFalse();
}
CS
run native-control 0 Calc.cs
report="$out/native-control/run/reports/mutation-report.json"
jq -e '[.testFiles[].tests[]] as $tests | [.files[].mutants[]] as $mutants |
  .run.complete and ($tests|map(.name)|sort)==["OutsideWorker","ReadsOther","RequiresLimit"] and
  ($mutants|length)==2 and all($mutants[]; .engine=="source" and .status=="Killed" and .matrixComplete) and
  all($mutants[]; . as $m | any($tests[]; .id==$m.killedBy[0] and (.name=="RequiresLimit" or .name=="ReadsOther")))' "$report" >/dev/null
[[ -n $(source_builds native-control) ]]
# 切替 DLL を使う対象は従来どおり worker の元の対照を通し、その失敗を隠さない
run worker-control 1
jq -e '.run.state=="failed" and (.run.failureReasons|to_entries|length==1 and (.[0].value|contains("original baseline did not pass")))' \
  "$out/worker-control/run/reports/mutation-report.json" >/dev/null
printf '%s\n' 'ok: a source-only target used the deployed native control the worker could not run; a mixed target kept the worker control'

# 名前と件数が同じでも UID の違うテストは配備済みの名簿に対応させない
cat > "$input/Directory.Build.targets" <<'XML'
<Project><PropertyGroup Condition="Exists('$(MSBuildThisFileDirectory).git')"><DefineConstants>$(DefineConstants);WITH_WORKTREE</DefineConstants></PropertyGroup></Project>
XML
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
#if WITH_WORKTREE
public class Deployed { [Test] public async Task SameName() => await Assert.That(Calc.Limit + OtherConstant.Expected).IsEqualTo(15); }
#else
public class Copied { [Test] public async Task SameName() => await Assert.That(Calc.Limit + OtherConstant.Expected).IsEqualTo(15); }
#endif
CS
run renamed-class 3 Calc.cs
report="$out/renamed-class/run/reports/mutation-report.json"
jq -e '(.run.complete|not) and ([.files[].mutants[]]|length==2 and all(.[]; .status=="Pending" and .killedBy==[]))' "$report" >/dev/null
for row in $(jq -r '.files[].mutants[].sourceEvidence' "$report"); do
  jq -e '.verdict.reason=="deployed-baseline-mismatch" and (.mutant|not) and [.baseline.results[].name]==["SameName"]' "$(dirname "$report")/$row" >/dev/null
done

# 配備済みの元のテストが失敗すれば、単体ビルドの元のテストが通るとしても単体ビルドを始めず、全候補を未判定にして対象の失敗を残す
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
public class Checks { [Test] public async Task SameName() => await Assert.That(Calc.Limit + OtherConstant.Expected).IsEqualTo(15); }
#if WITH_WORKTREE
public class DeployedOnly { [Test] public async Task FailsInDeployment() => await Assert.That(Calc.Limit).IsEqualTo(0); }
#endif
CS
run deployed-failure 1 Calc.cs
report="$out/deployed-failure/run/reports/mutation-report.json"
jq -e '.run.state=="failed" and (.run.complete|not) and .run.unjudgedBy.runnerFailure==2 and
  (.run.failureReasons|to_entries|length==1 and (.[0].value|contains("baseline-failures") and contains("FailsInDeployment"))) and
  ([.files[].mutants[]]|length==2 and all(.[]; .engine=="source" and .status=="Pending" and .killedBy==[] and .sourceEvidence==null and
    (.statusReason|contains("deployed original baseline"))))' "$report" >/dev/null
[[ -z $(source_builds deployed-failure) ]]
printf '%s\n' 'ok: a same-named test with another UID stayed pending; a failing deployed original left every source mutant pending without source builds'

# 名簿は通常起動と同じく Explicit を除くので、通常起動の単体ビルドで Explicit だけが検出する変異は Survived になる
cat > "$input/Frameworks.Tunit.Tests/Checks.cs" <<'CS'
public class Ordinary { [Test] public async Task Passes() => await Assert.That(Calc.Limit).IsGreaterThan(0); }
[Explicit]
public class Deliberate { [Test] public async Task OnlyKiller() => await Assert.That(Calc.Limit).IsEqualTo(10); }
CS
run explicit-omitted 0 Calc.cs
report="$out/explicit-omitted/run/reports/mutation-report.json"
jq -e '.run.complete and ([.files[].mutants[]]|length==2 and all(.[]; .status=="Survived")) and [.testFiles[].tests[].name]==["Passes"]' "$report" >/dev/null
printf '%s\n' 'ok: an unfiltered native run established survival with the explicit test left out of the roster'
