#!/usr/bin/env bash
# Public CLI verdicts for a failing original, a process exit narrowed to the test that causes it and a real assertion.
set -euo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)"
cli=${MUTATION_CLI_DLL:-"$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"}
fixture="$repo/tests/performance/redesign/workloads/oracle"
source "$repo/tests/e2e/medium/scratch.sh"
if [[ $# == 0 ]]; then root="$(mktemp -d)"; discard_on_success "$root"; else root="$(realpath -m "$1")"; fi
mkdir -p "$root/Oracle.Target" "$root/Oracle.Target.Tests"
cp "$fixture/Directory.Build.props" "$root/"
printf '<Project/>\n' > "$root/Directory.Packages.props"
for p in Oracle.Target Oracle.Target.Tests; do cp "$fixture/$p/$p.csproj" "$root/$p/"; done
cat > "$root/Oracle.Target/Calc.cs" <<'CS'
public class Calc {
 public int A(int a, int b) => a + b;
 public int B(int a, int b) => a + b;
 public int C(int a, int b) => a + b;
 public int D(int a, int b) => a + b;
}
CS
cat > "$root/Oracle.Target.Tests/Tests.cs" <<'CS'
using Xunit;
public class Suite {
 [Fact] public void A() {
   using var ledger = AcquireLedger();
   int result = new Calc().A(3,1);
   if (result == 2 && Environment.GetEnvironmentVariable("MUTATION_FIXTURE") == "crash") Environment.Exit(23);
   Assert.Equal(Environment.GetEnvironmentVariable("MUTATION_FIXTURE") == "original-fail" ? 99 : 4, result);
 }
 [Fact] public void B() => Assert.Equal(3, new Calc().B(3,0));
 [Fact] public void C() => Assert.Equal(4, new Calc().C(3,1));
 private static IDisposable? AcquireLedger() {
   var path = Environment.GetEnvironmentVariable("MUTATION_TEST_LEDGER");
   if (string.IsNullOrEmpty(path)) return null;
   try {
     var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
     Thread.Sleep(1000);
     return stream;
   } catch (IOException) {
     File.WriteAllText(path + ".conflict", "concurrent access");
     throw;
   }
 }
}
CS
for scenario in normal review original-fail crash; do
  out="$root/out/$scenario"; status=0
  mode=strict; [[ "$scenario" != review ]] || mode=review
  concurrency=1; ledger=""
  if [[ "$scenario" == normal ]]; then concurrency=2; ledger="$root/ledger-$RANDOM-$$"; fi
  MUTATION_FIXTURE="$scenario" MUTATION_TEST_LEDGER="$ledger" dotnet "$cli" run --project "$root/Oracle.Target/Oracle.Target.csproj" \
    --test-project "$root/Oracle.Target.Tests/Oracle.Target.Tests.csproj" --ignore-operators MethodBodyNullifier \
    --mode "$mode" --evidence --concurrency "$concurrency" --output "$out" || status=$?
  report="$out/reports/mutation-report.json"
  case "$scenario" in
    normal|review)
      test "$status" = 0
      jq -e '.run.complete and .run.scorePolicyVersion == 2 and ([.testFiles[].tests[].id] | length == 3) and ([.files[].mutants[] | [.location.start.line,.status]] | sort == [[2,"Killed"],[3,"Survived"],[4,"Killed"],[5,"NoCoverage"]])' "$report" >/dev/null
      jq -e '([.testFiles[].tests[]] | INDEX(.id)) as $tests | all(.files[].mutants[] | select(.status == "Killed"); (.killedBy | length) == 1 and ($tests[.killedBy[0]].name | startswith("Suite.")))' "$report" >/dev/null
      if [[ "$scenario" == normal ]]; then [[ -f "$ledger" && ! -e "$ledger.conflict" ]]; fi
      ;;
    original-fail)
      test "$status" = 1
      jq -e '.run.state == "failed" and (.files | length) == 0 and any(.run.failureReasons[]; contains("original baseline"))' "$report" >/dev/null
      ;;
    crash)
      test "$status" = 0
      jq -e '([.testFiles[].tests[]] | INDEX(.id)) as $tests | .run.complete and .run.unjudgedBy.runnerFailure == 0 and ([.files[].mutants[] | [.location.start.line,.status]] | sort == [[2,"Killed"],[3,"Survived"],[4,"Killed"],[5,"NoCoverage"]]) and ([.files[].mutants[] | select(.location.start.line == 2) | [.killedBy[] | $tests[.].name]] == [["Suite.A"]])' "$report" >/dev/null
      ;;
  esac
  evidence="$out/reports/$(jq -er .run.evidencePath "$report")"
  jq -se 'any(.[]; .request.cmd == "init" and (.request | has("instruction") and .instruction == null)) and any(.[]; .response.kind == "opened" and .response.target.mvid and .response.tests.mvid)' "$evidence"/*/*.jsonl >/dev/null
  if [[ "$scenario" == crash ]]; then jq -se 'any(.[]; .stop == "end-of-stream" or .stop == "broken-pipe")' "$evidence"/*/*.jsonl >/dev/null; fi
  echo "PASS $scenario exit=$status statuses=$(jq -c '[.files[].mutants[].status]' "$report")"
done

out=$(mktemp -d "$root/out/retention-XXXXXXXX")
mkdir -p "$out"/{work/Oracle.Target,mutated/Oracle.Target,since/work,run-previous/work}
sentinels=(work/build.binlog work/Oracle.Target/snapshot.json mutated/Oracle.Target/Oracle.Target.dll since/work/keep run-previous/work/keep)
for path in "${sentinels[@]}"; do printf 'not engine-owned\n' > "$out/$path"; done
strict=(dotnet "$cli" run --project "$root/Oracle.Target/Oracle.Target.csproj"
  --test-project "$root/Oracle.Target.Tests/Oracle.Target.Tests.csproj" --operators BinaryOperatorMutator --concurrency 1 --output "$out")
MUTATION_FIXTURE=normal "${strict[@]}"
jq -e '.run.complete and (.run.evidencePath == null) and ([.files[].mutants[]] | length == 4)' "$out/reports/mutation-report.json" >/dev/null
for path in "${sentinels[@]}"; do grep -Fxq 'not engine-owned' "$out/$path"; done
saved=$(cd "$out" && find selections -name snapshot.json)
[[ $(jq '[.files[][]] | length' "$out/$saved") == 4 ]]
diff -u <(printf '%s\n' "${sentinels[@]}" "$saved" run.lock reports/{mutation-report.json,mutation-report.sarif,timings.json} | sort) \
        <(find "$out" -type f -printf '%P\n' | sort)
[[ $(find "$out" -maxdepth 1 -type d -name 'run-*' -printf '%f\n') == run-previous ]]
dotnet "$cli" html --report "$out/reports/mutation-report.json" > "$out.html"
grep -qi '<html' "$out.html"

status=0
MUTATION_FIXTURE=original-fail "${strict[@]}" > "$out.baseline.log" 2>&1 || status=$?
[[ "$status" == 1 ]]
jq -e '.run.state == "failed"' "$out/reports/mutation-report.json" >/dev/null
failed=$(sed -n 's/^診断用の作業先: //p' "$out.baseline.log")
[[ "$failed" == "$out/run-"* && -s "$failed/work/build.binlog" ]]

mv "$out/reports/timings.json" "$out/timings.before.json"
mkdir "$out/reports/timings.json"
status=0
MUTATION_FIXTURE=normal "${strict[@]}" > "$out.report.log" 2>&1 || status=$?
[[ "$status" != 0 ]]
unpublished=$(sed -n 's/^診断用の作業先: //p' "$out.report.log")
[[ "$unpublished" == "$out/run-"* && "$unpublished" != "$failed" ]]
[[ -s "$unpublished/work/build.binlog" && -s "$unpublished/mutated/Oracle.Target/Oracle.Target.dll" ]]
[[ -s "$failed/work/build.binlog" && -d "$out/reports/timings.json" ]]
echo 'PASS a completed run keeps its verdicts and reclaims only its own work; baseline and report failures retain distinct diagnostics'

bash "$repo/tests/e2e/medium/verification/verify-roster.sh" "$root/out/changed-roster"
