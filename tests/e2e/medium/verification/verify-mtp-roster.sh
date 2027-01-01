#!/usr/bin/env bash
# A cached UID selection hides this mutant-only data row. Both strict policies must reject it.
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
frameworks="$repo/tests/e2e/medium/frameworks"
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/out}")
source "$repo/tests/e2e/medium/contention.sh"

# 一回の走行
# 走らせ直しでも痕跡を数え直せるように前の回の痕跡を消して開始
# $@: Frameworks.Target と TUnit の test project に足す引数
roster_once() {
  rm -rf "${ROSTER_TRACE:?}"; mkdir -p "$ROSTER_TRACE"
  dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
    --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" "$@"
}

# 競合で未判定の変異が残る間は走らせ直す走行(終了コードの置き場は rc)
# 照合する走行は判定を継承しないので走らせ直す対象は全体
# $1: 出力 directory
# $2 以降: roster_once へ渡す引数
roster_run() {
  local output=$1; shift
  rc=0; roster_once "$@" --output "$output" || rc=$?
  if [[ $rc == 3 ]]; then
    contention_status=$rc
    settle_contended "$output" roster_once "$@" --output "$output"
    rc=$contention_status
  fi
}
cp "$frameworks/Directory.Build.props" "$root/"
printf 'bin/\nobj/\n' >"$root/.gitignore"
git -C "$root" init -q
for project in Frameworks.Target Frameworks.Tunit.Tests; do
  mkdir "$root/$project"
  cp "$frameworks/$project/$project.csproj" "$root/$project/"
done
cat >"$root/Frameworks.Target/Calc.cs" <<'CS'
public static class Calc { public static int Limit(int a, int b) => a + b; }
CS
cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    private static void Record(string phase) => Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("ROSTER_TRACE")!, phase, Environment.ProcessId.ToString()));
    public static IEnumerable<int> Cases() {
        Record("scanned");
        yield return 0;
        if (Calc.Limit(3, 1) == 2) yield return 1;
    }
    [Test, MethodDataSource(nameof(Cases))] public async Task Test_case(int value) {
        Record("ran");
        await Assert.That(value).IsEqualTo(0);
    }
}
CS
for mode in matrix first-failure; do
  args=(); [[ $mode != matrix ]] || args+=(--detection-matrix)
  export ROSTER_TRACE="$root/trace-$mode"
  roster_run "$out/$mode" --ignore-operators MethodBodyNullifier --mode strict "${args[@]}"
  [[ $rc == 3 ]]
  report="$out/$mode/reports/mutation-report.json"
  jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Pending" and (.[0].statusReason | contains("roster"))' "$report" >/dev/null
  if [[ $mode == matrix ]]; then
    jq -e '.files[].mutants[] | .testsCompleted==0 and .matrixComplete==false' "$report" >/dev/null
  fi
  scans=("$ROSTER_TRACE/scanned/"*); runs=("$ROSTER_TRACE/ran/"*)
  # Each policy verifies discovery inside the active run, even if the mutant creates the first failure.
  # Without the matrix, the serial walk control adds a worker and its discovery child. Its hit is the data source
  # enumeration outside any test, so the mutant goes to isolation and no walk worker starts.
  if [[ $mode == matrix ]]; then expected='4 3'; else expected='6 4'; fi
  [[ "${#scans[@]} ${#runs[@]}" == "$expected" ]]
done
echo 'ok: both strict policies rejected the additional active UID; the full matrix used a single traversal per inactive/active worker'

cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    [Test, Explicit] public async Task Requested_by_uid() => await Assert.That(Calc.Limit(3, 1)).IsEqualTo(4);
}
CS
roster_run "$out/explicit" --ignore-operators MethodBodyNullifier --mode strict --detection-matrix
[[ $rc == 1 ]]
jq -e '.run.state=="failed" and (.run.failureReasons | keys)==["Frameworks.Target"]
  and (.run.failureReasons["Frameworks.Target"] | test("^NoTestsFound: .*Frameworks\\.Tunit\\.Tests\\.dll$"))' "$out/explicit/reports/mutation-report.json" >/dev/null
echo 'ok: a suite of explicit tests alone has no tests to run'

export ROSTER_TRACE="$root/trace-mixed"
cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    public static void Seen(string which) => File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("ROSTER_TRACE")!, Environment.ProcessId.ToString()), which + "\n");
    [Test] public async Task Always_passes() { Seen("ordinary"); await Assert.That(Calc.Limit(4, 0)).IsEqualTo(4); }
}
[Explicit]
public class Deliberate {
    [Test] public async Task Only_killer() { Suite.Seen("explicit"); await Assert.That(Calc.Limit(3, 1)).IsEqualTo(4); }
}
CS
roster_run "$out/mixed" --ignore-operators MethodBodyNullifier --mode strict --detection-matrix
[[ $rc == 0 ]]
jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Survived" and .[0].testsCompleted==1 and .[0].matrixComplete and .[0].killedBy==[]' \
  "$out/mixed/reports/mutation-report.json" >/dev/null
traces=("$ROSTER_TRACE/"*)
[[ ${#traces[@]} == 3 ]]
for trace in "${traces[@]}"; do [[ $(<"$trace") == ordinary ]]; done
echo 'ok: like a plain run, the controls and the matrix left out the explicit test that alone detects the mutant'

cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    public static IEnumerable<int> Cases() {
        Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("ROSTER_TRACE")!, "scanned", Environment.ProcessId.ToString()));
        yield return 1;
    }
    [Test, MethodDataSource(nameof(Cases))]
    public async Task Only_killer(int b) => await Assert.That(Calc.Limit(3, b)).IsEqualTo(4);
}
CS
export ROSTER_TRACE="$root/trace-killer"
roster_run "$out/killer" --ignore-operators MethodBodyNullifier --mode strict
# The serial walk control and the walk worker each add a worker and its discovery child. The walk worker judges the
# mutant, so the mutant adds neither a worker nor a discovery.
scans=("$ROSTER_TRACE/scanned/"*)
if [[ $rc != 0 ]] || ! jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Killed" and .[0].proof=="walk" and (.[0].killedBy | length==1)' \
  "$out/killer/reports/mutation-report.json" >/dev/null || [[ ${#scans[@]} != 7 ]]; then
  echo "FAIL first-failure killer: exit $rc (expected 0), data source scans ${#scans[@]} (expected 7)"
  jq -c '[.files[].mutants[] | {status, proof, statusReason, killedBy}]' "$out/killer/reports/mutation-report.json"
  jq -c '{counters, mutants}' "$out/killer/reports/timings.json"
  exit 1
fi
echo 'ok: first-failure used the pre-filter roster and attributed the actual failure without a separate mutant discovery'

cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    [Test] public async Task Finished() => await Assert.That(Calc.Limit(4, 0)).IsEqualTo(4);
    [Test, DependsOn(nameof(Finished))]
    public async Task Early_failure() => await Assert.That(Calc.Limit(3, 1)).IsEqualTo(4);
    [Test, DependsOn(nameof(Early_failure), ProceedOnFailure = true)]
    public async Task Never_finishes_on_mutant() {
        if (Calc.Limit(3, 1) != 4) await Task.Delay(Timeout.InfiniteTimeSpan);
    }
}
CS
roster_run "$out/interrupted" --ignore-operators MethodBodyNullifier --mode strict --detection-matrix
[[ $rc == 3 ]]
jq -e '
  ([.testFiles[].tests[]] | INDEX(.id)) as $tests |
  def names: map($tests[.].name);
  .run.complete==false and ([.files[].mutants[]] | length==1 and (.[0] |
    .status=="Timeout" and .killedBy==[] and .matrixComplete==false and .testsCompleted==2 and
    (.notRunTestIds | names)==["Never_finishes_on_mutant"] and
    (.interruptedMatrixRuns | length==2 and (map(.runId) | unique | length)==2 and
      all(.[]; (.passedTestIds | names)==["Finished"] and (.failedTestIds | names)==["Early_failure"]))
  ))' "$out/interrupted/reports/mutation-report.json" >/dev/null
echo 'ok: the failed UID and prior pass survived both worker deadlines without completing the stalled case'

cat >"$root/Frameworks.Target/Calc.cs" <<'CS'
public static class Calc
{
    public static bool Left() => true;
    public static bool Right() => true;
    public static bool Detached() => true;
    public static bool Never() => true;
}
CS
cat >"$root/Frameworks.Tunit.Tests/Suite.cs" <<'CS'
public class Suite {
    [Test] public async Task Left() => await Assert.That(await Task.Run(Calc.Left)).IsTrue();
    [Test] public async Task Right() => await Assert.That(await Task.Run(Calc.Right)).IsTrue();
    [Test] public async Task Detached() {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadPool.UnsafeQueueUserWorkItem<TaskCompletionSource<bool>>(static done => done.SetResult(Calc.Detached()), result, false);
        await Assert.That(await result.Task).IsTrue();
    }
}
CS
roster_run "$out/context" --operators LiteralMutator --mode review --concurrency 1 --detection-matrix
[[ $rc == 0 ]]
jq -e '
  ([.testFiles[].tests[]] | INDEX(.id)) as $tests |
  [.files[].mutants[] | {line:.location.start.line, status, planned:(.plannedTestIds | length),
    killers:[.killedBy[]? | $tests[.].name]}] | sort_by(.line) ==
  [{line:3,status:"Killed",planned:1,killers:["Left"]}, {line:4,status:"Killed",planned:1,killers:["Right"]},
   {line:5,status:"Killed",planned:3,killers:["Detached"]}, {line:6,status:"NoCoverage",planned:0,killers:[]}]' \
  "$out/context/reports/mutation-report.json" >/dev/null
echo 'ok: review kept async owners separate and ran the whole passing roster for an unowned hit'
