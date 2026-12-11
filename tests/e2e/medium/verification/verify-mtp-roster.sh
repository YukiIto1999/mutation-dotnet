#!/usr/bin/env bash
# A cached UID selection hides this mutant-only data row. Both strict policies must reject it.
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
frameworks="$repo/tests/e2e/medium/frameworks"
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
root=$(mktemp -d); trap 'rm -rf "$root"' EXIT
out=$(realpath -m "${1:-$root/out}")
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
  rc=0; dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
    --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --ignore-operators MethodBodyNullifier \
    --mode strict "${args[@]}" --output "$out/$mode" || rc=$?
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
dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
  --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --ignore-operators MethodBodyNullifier \
  --mode strict --detection-matrix --output "$out/explicit"
jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Killed" and .[0].testsCompleted==1 and .[0].matrixComplete' \
  "$out/explicit/reports/mutation-report.json" >/dev/null
echo 'ok: a suite requiring explicit UID selection retained its control and complete matrix'

export ROSTER_TRACE="$root/trace-mixed"
mkdir "$ROSTER_TRACE"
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
dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
  --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --ignore-operators MethodBodyNullifier \
  --mode strict --detection-matrix --output "$out/mixed"
jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Killed" and .[0].testsCompleted==2 and .[0].matrixComplete and (.[0].killedBy | length==1)' \
  "$out/mixed/reports/mutation-report.json" >/dev/null
traces=("$ROSTER_TRACE/"*)
[[ ${#traces[@]} == 3 ]]
for trace in "${traces[@]}"; do [[ $(sort "$trace") == $'explicit\nordinary' ]]; done
echo 'ok: Explicit alone killed the mutant in a complete mixed two-test suite'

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
dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
  --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --ignore-operators MethodBodyNullifier \
  --mode strict --output "$out/killer"
jq -e '[.files[].mutants[]] | length==1 and .[0].status=="Killed" and .[0].proof=="walk" and (.[0].killedBy | length==1)' \
  "$out/killer/reports/mutation-report.json" >/dev/null
# The serial walk control and the walk worker each add a worker and its discovery child. The walk worker judges the
# mutant, so the mutant adds neither a worker nor a discovery.
scans=("$ROSTER_TRACE/scanned/"*); [[ ${#scans[@]} == 7 ]]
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
rc=0; dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
  --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --ignore-operators MethodBodyNullifier \
  --mode strict --detection-matrix --output "$out/interrupted" || rc=$?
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
dotnet "$cli" run --project "$root/Frameworks.Target/Frameworks.Target.csproj" \
  --test-project "$root/Frameworks.Tunit.Tests/Frameworks.Tunit.Tests.csproj" --operators LiteralMutator \
  --mode review --concurrency 1 --detection-matrix --output "$out/context"
jq -e '
  ([.testFiles[].tests[]] | INDEX(.id)) as $tests |
  [.files[].mutants[] | {line:.location.start.line, status, planned:(.plannedTestIds | length),
    killers:[.killedBy[]? | $tests[.].name]}] | sort_by(.line) ==
  [{line:3,status:"Killed",planned:1,killers:["Left"]}, {line:4,status:"Killed",planned:1,killers:["Right"]},
   {line:5,status:"Killed",planned:3,killers:["Detached"]}, {line:6,status:"NoCoverage",planned:0,killers:[]}]' \
  "$out/context/reports/mutation-report.json" >/dev/null
echo 'ok: review kept async owners separate and ran the whole passing roster for an unowned hit'
