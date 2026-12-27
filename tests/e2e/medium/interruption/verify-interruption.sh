#!/usr/bin/env bash
# review の継承は SIGTERM と SIGKILL と入力の置き換わりの後に確認し、strict の明示的な再開は中断した同じ走行に限って新しく全件を判定することを確認する
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../../../.." && pwd)"
medium="$repo_root/tests/e2e/medium"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"

source "$repo_root/tests/e2e/medium/scratch.sh"
work="$(mktemp -d)"
background=""
cleanup() {
  local status=$?
  [ -z "$background" ] || kill -KILL "$background" 2>/dev/null || true
  pkill -KILL -f "Mutation.Worker.dll.*$work" 2>/dev/null || true
  finish_scratch "$status" "$work"
}
trap cleanup EXIT

# 判定に 0.4 秒かかる 6 件のテストを持つ対象と、速く終わる検証フィクスチャの対象を、一つの走行で順に検査する
cp "$medium/interruption/Directory.Build.props" "$work/"
cp -r "$medium/interruption/Pauses.Target" "$medium/interruption/Pauses.Target.Tests" \
  "$medium/verification/Fixture.Target" "$medium/verification/Fixture.Target.Tests" "$work/"
rm -rf "$work"/*/bin "$work"/*/obj
projects="$work/Pauses.Target/Pauses.Target.csproj,$work/Fixture.Target/Fixture.Target.csproj"
tests="$work/Pauses.Target.Tests/Pauses.Target.Tests.csproj,$work/Fixture.Target.Tests/Fixture.Target.Tests.csproj"

fail=0
check() {
  local label="$1" expected="$2" actual="$3"
  if [ "$expected" = "$actual" ]; then
    echo "ok   $label = $actual"
  else
    echo "FAIL $label expected=$expected actual=$actual"
    fail=1
  fi
}

# bash の exec は `_` を更新しないため、通常起動と再開の環境同一性がずれないよう dotnet の path に固定する。
run_cli() {
  exec env _="$(command -v dotnet)" dotnet "$cli" run --mode review --project "$projects" --test-project "$tests" --concurrency 1 "$@"
}


# 時間のかかる対象の変異ごとの判定。位置と置換と status を並べ替えた一行ずつ。Pending は含めない
settled() {
  jq -r '[.files | to_entries[] | select(.key | startswith("Pauses.Target/")) | .value.mutants[]
          | select(.status != "Pending")
          | "\(.location.start.line):\(.location.start.column) \(.replacement) \(.status)"] | sort | .[]' "$1"
}

# 走行の log の「共有ホスト N 件 / 隔離 process M 件」の和と、「前回の保存から K 件の判定を継承」の和
executed_total() { { grep -oE '共有ホスト [0-9]+ 件 / 隔離 process [0-9]+ 件' "$1" || true; } | grep -oE '[0-9]+' | awk '{ s += $1 } END { print s + 0 }'; }
inherited_total() { { grep -oE '前回の保存から [0-9]+ 件の判定を継承' "$1" || true; } | grep -oE '[0-9]+' | awk '{ s += $1 } END { print s + 0 }'; }

# 時間のかかる対象の追記の記録が、一行目の保存と三件の判定の行を持つまで待つ
wait_for_three_verdicts() {
  local journal="$1" pid="$2" waited=0
  while [ "$waited" -lt 1200 ]; do
    if [ -f "$journal" ] && [ "$(wc -l < "$journal")" -ge 4 ]; then
      return 0
    fi
    kill -0 "$pid" 2>/dev/null || { echo "FAIL 三件の判定の前に走行が終わった"; return 1; }
    sleep 0.25
    waited=$((waited + 1))
  done
  echo "FAIL 三件の判定の行を待ちきれなかった"
  return 1
}

# 走行が残した worker の process が消えるまで待った後に残る件数
leftover_workers() {
  local waited=0
  while pgrep -f "Mutation.Worker.dll.*$work" > /dev/null && [ "$waited" -lt 1200 ]; do
    sleep 0.25
    waited=$((waited + 1))
  done
  pgrep -fc "Mutation.Worker.dll.*$work" || true
}

# 参照: 途中で止めない走行
(run_cli --output "$work/full") > "$work/full.log" 2>&1 || { echo "FAIL 参照の走行"; tail -20 "$work/full.log"; exit 1; }
full_report="$work/full/reports/mutation-report.json"
settled "$full_report" > "$work/full.settled"
check "参照の走行の状態" completed "$(jq -r '.run.state' "$full_report")"
check "参照の走行の Pending" 0 "$(jq '[.files[].mutants[] | select(.status == "Pending")] | length' "$full_report")"
total=$(wc -l < "$work/full.settled")
echo "     時間のかかる対象の変異 $total 件"
[ "$total" -ge 8 ] || { echo "FAIL 時間のかかる対象の変異が少なすぎる"; fail=1; }

# SIGTERM: 三件の判定を確定した後に送る。二つ目の対象には取りかからない
# timeout は一度の停止を子 process とその group へ二重に送るので、続けて届いた二つ目の信号で強制的に終わらないことも確かめる
(run_cli --output "$work/term") > "$work/term.log" 2>&1 &
background=$!
wait_for_three_verdicts "$work/term/work/Pauses.Target/snapshot.verdicts.jsonl" "$background" || exit 1
kill -TERM "$background"
sleep 0.2
kill -TERM "$background" 2>/dev/null || true
status=0
wait "$background" || status=$?
background=""
check "SIGTERM の終了コード" 143 "$status"

term_report="$work/term/reports/mutation-report.json"
term_timings="$work/term/reports/timings.json"
check "報告が残る" true "$([ -f "$term_report" ] && echo true || echo false)"
check "報告の走行の状態" interrupted "$(jq -r '.run.state' "$term_report")"
check "報告の complete" false "$(jq '.run.complete' "$term_report")"
check "timings の走行の状態" interrupted "$(jq -r '.run.state' "$term_timings")"
check "取りかからなかった対象" Fixture.Target "$(jq -r '.run.interruptedTargets | join(",")' "$term_report")"
settled "$term_report" > "$work/term.settled"
kept=$(wc -l < "$work/term.settled")
pending=$(jq '[.files[].mutants[] | select(.status == "Pending")] | length' "$term_report")
[ "$kept" -ge 3 ] && echo "ok   判定を確定した変異が報告に残る = $kept" || { echo "FAIL 判定を確定した変異が $kept 件しか残らない"; fail=1; }
[ "$pending" -ge 1 ] && echo "ok   判定を確定できなかった変異は Pending = $pending" || { echo "FAIL Pending が無い"; fail=1; }
check "Pending の件数が run と一致" "$pending" "$(jq '.run.unjudged' "$term_report")"
check "止めた時点で確定した判定は、止めない走行の判定と同じ" "" "$(LC_ALL=C comm -23 "$work/term.settled" "$work/full.settled")"
check "snapshot が残る" true "$([ -f "$work/term/work/Pauses.Target/snapshot.json" ] && echo true || echo false)"
check "追記の記録は snapshot に畳まれて消える" false "$([ -f "$work/term/work/Pauses.Target/snapshot.verdicts.jsonl" ] && echo true || echo false)"
check "SIGTERM の後に残る worker" 0 "$(leftover_workers)"

# 続き: 同じ command に --with-baseline を足すと、確定済みの判定を継承して残りだけを実行する
(run_cli --output "$work/term" --with-baseline) > "$work/term-resume.log" 2>&1 || { echo "FAIL SIGTERM の続きの走行"; tail -20 "$work/term-resume.log"; exit 1; }
resume_report="$work/term/reports/mutation-report.json"
check "続きの走行の状態" completed "$(jq -r '.run.state' "$resume_report")"
check "続きの走行の判定は、止めない走行の判定と同じ" "" "$(diff <(settled "$resume_report") "$work/full.settled" || true)"
check "続きの走行が継承した判定の件数" "$kept" "$(inherited_total "$work/term-resume.log")"
check "続きの走行が実行した変異は、残りだけ" "$(( $(executed_total "$work/full.log") - kept ))" "$(executed_total "$work/term-resume.log")"

# SIGKILL: 報告は書けないが、追記の記録が判定を残し、続きの走行が使う
(run_cli --output "$work/kill") > "$work/kill.log" 2>&1 &
background=$!
wait_for_three_verdicts "$work/kill/work/Pauses.Target/snapshot.verdicts.jsonl" "$background" || exit 1
kill -KILL "$background"
wait "$background" 2>/dev/null || true
background=""
check "SIGKILL の後に報告は無い" false "$([ -f "$work/kill/reports/mutation-report.json" ] && echo true || echo false)"
kept_by_journal=$(( $(wc -l < "$work/kill/work/Pauses.Target/snapshot.verdicts.jsonl") - 1 ))
[ "$kept_by_journal" -ge 3 ] && echo "ok   追記の記録が判定を残す = $kept_by_journal" || { echo "FAIL 追記の記録の判定が $kept_by_journal 件しか無い"; fail=1; }
check "SIGKILL の後に残る worker" 0 "$(leftover_workers)"
(run_cli --output "$work/kill" --with-baseline) > "$work/kill-resume.log" 2>&1 || { echo "FAIL SIGKILL の続きの走行"; tail -20 "$work/kill-resume.log"; exit 1; }
kill_report="$work/kill/reports/mutation-report.json"
check "SIGKILL の続きの走行の状態" completed "$(jq -r '.run.state' "$kill_report")"
check "SIGKILL の続きの走行の判定は、止めない走行の判定と同じ" "" "$(diff <(settled "$kill_report") "$work/full.settled" || true)"
check "SIGKILL の続きの走行が継承した判定の件数" "$kept_by_journal" "$(inherited_total "$work/kill-resume.log")"

# 走行の間に配備済みの assembly が別の内容に置き換わると、前に確定した判定だけを残して止まり、元の内容に戻せば続きから判定できる
deployed=$(find "$work/Pauses.Target.Tests/bin" -name Pauses.Target.dll)
check "配備済みの対象の assembly の数" 1 "$(printf '%s\n' "$deployed" | grep -c .)"
(run_cli --output "$work/replaced") > "$work/replaced.log" 2>&1 &
background=$!
wait_for_three_verdicts "$work/replaced/work/Pauses.Target/snapshot.verdicts.jsonl" "$background" || exit 1
cp "$deployed" "$work/original.dll"
cp "$deployed" "$work/other.dll"
printf 'x' >> "$work/other.dll"
mv "$work/other.dll" "$deployed"
status=0
wait "$background" || status=$?
background=""
replaced_report="$work/replaced/reports/mutation-report.json"
check "置き換わった走行の終了コード" 3 "$status"
check "置き換わった走行の状態" unjudged "$(jq -r '.run.state' "$replaced_report")"
settled "$replaced_report" > "$work/replaced.settled"
kept=$(wc -l < "$work/replaced.settled")
[ "$kept" -ge 3 ] && echo "ok   置き換わる前に確定した判定が残る = $kept" || { echo "FAIL 置き換わる前の判定が $kept 件しか残らない"; fail=1; }
check "置き換わる前の判定は、止めない走行の判定と同じ" "" "$(LC_ALL=C comm -23 "$work/replaced.settled" "$work/full.settled")"
check "残りは入力の置き換わりを理由に未判定" "$((total - kept))" "$(jq '.run.unjudgedBy.inputsChanged' "$replaced_report")"
check "理由が置き換わった file を挙げる" "$((total - kept))" \
  "$(jq --arg path "$deployed" '[.files[].mutants[] | select(.status == "Pending" and (.statusReason | contains($path)))] | length' "$replaced_report")"
check "要約が置き換わった file を挙げる" 1 "$(grep -F '走行の間に入力の内容が置き換わり' "$work/replaced.log" | grep -Fc "$deployed")"
check "次の対象は判定を終える" 0 "$(jq '[.files | to_entries[] | select(.key | startswith("Fixture.Target/")) | .value.mutants[] | select(.status == "Pending")] | length' "$replaced_report")"
check "置き換わりの後に残る worker" 0 "$(leftover_workers)"
mv "$work/original.dll" "$deployed"
(run_cli --output "$work/replaced" --with-baseline) > "$work/replaced-resume.log" 2>&1 || { echo "FAIL 置き換わりの続きの走行"; tail -20 "$work/replaced-resume.log"; exit 1; }
check "続きの走行の判定は、止めない走行の判定と同じ" "" "$(diff <(settled "$replaced_report") "$work/full.settled" || true)"
check "続きの走行が Pauses.Target から継承した判定の件数" "$kept" \
  "$(jq '[.files | to_entries[] | select(.key | startswith("Pauses.Target/")) | .value.mutants[] | select(.proof == "inherited")] | length' "$replaced_report")"

strict_output="$work/strict"
# SIGKILL で止めた走行は、証明付き共有実行の一時 directory を消せない。作業領域の中に置き、後始末で一緒に消す
strict_temporary="$work/temporary"
mkdir "$strict_temporary"
run_strict() {
  exec env _="$(command -v dotnet)" TMPDIR="$strict_temporary" dotnet "$cli" run --mode strict --project "${projects%%,*}" \
    --test-project "${tests%%,*}" --concurrency 1 --output "$strict_output" "$@"
}

wait_for_checkpoint() {
  local log="$1" pid="$2" receipt waited=0
  while [ "$waited" -lt 1200 ]; do
    if receipt=$(grep -m 1 '^checkpoint token: ' "$log"); then
      printf '%s\n' "$receipt"
      return 0
    fi
    kill -0 "$pid" 2>/dev/null || { echo "FAIL token の発行前に走行が終わった"; return 1; }
    sleep 0.25
    waited=$((waited + 1))
  done
  echo "FAIL token の発行を待ちきれなかった"
  return 1
}

expect_refusal() {
  local label="$1" reason="$2" status=0
  shift 2
  (run_strict "$@") > "$work/strict-refused.log" 2>&1 || status=$?
  check "$label の終了コード" 1 "$status"
  check "$label の理由" 1 "$(grep -Fc "$reason" "$work/strict-refused.log")"
}

(run_strict --checkpoint) > "$work/strict.log" 2>&1 &
background=$!
receipt=$(wait_for_checkpoint "$work/strict.log" "$background") || { tail -20 "$work/strict.log"; exit 1; }
token="${receipt#checkpoint token: }"
token="${token%%;*}"
attempt="${receipt#*; attempt: }"
expect_refusal "実行中の走行の再開" "$strict_output を占有できない" --resume "$token"
expect_refusal "使用中の出力先での別の走行" "$strict_output を占有できない"
strict_journal="$attempt/work/Pauses.Target/snapshot.verdicts.jsonl"
wait_for_three_verdicts "$strict_journal" "$background" || exit 1
kill -KILL "$background"
status=0
wait "$background" 2>/dev/null || status=$?
background=""
check "strict SIGKILL の終了コード" 137 "$status"
check "strict SIGKILL の後に残る worker" 0 "$(leftover_workers)"
cp "$strict_journal" "$work/strict-before.jsonl"

strict_report="$strict_output/reports/mutation-report.json"
expect_refusal "不明な token" "対応する再開記録がない" --resume 00000000000000000000000000000000
expect_refusal "異なる実行の指定" "実行の指定が前の試行と一致しません" --resume "$token" --break-at 1
source_file="$work/Pauses.Target/Arithmetic.cs"
cp "$source_file" "$work/original-source"
printf '\n// changed input\n' >> "$source_file"
expect_refusal "変更した入力" "入力の指紋が前の試行と一致しません" --resume "$token"
cp "$work/original-source" "$source_file"
check "再開の拒否で報告を書かない" false "$([ -f "$strict_report" ] && echo true || echo false)"

(run_strict --resume "$token") > "$work/strict-resume.log" 2>&1 || { echo "FAIL strict の再開"; tail -20 "$work/strict-resume.log"; exit 1; }
check "再開した走行の token" 1 "$(grep -Fc "checkpoint token: $token;" "$work/strict-resume.log")"
check "strict の再判定の通知" 1 "$(grep -c '^resume: fresh-recheck' "$work/strict-resume.log")"
check "strict は判定を継承しない" 0 "$(inherited_total "$work/strict-resume.log")"
check "strict で baseline を取り直す" 1 "$(grep -c '^baseline 完了' "$work/strict-resume.log")"
check "strict の再開後の状態" "strict:completed" "$(jq -r '.run | "\(.executionPolicy):\(.state)"' "$strict_report")"
timings="$strict_output/reports/timings.json"
check "strict は確定済みも含む全変異を、未被覆を除いて実際にテストで判定し直した" \
  "$(jq -r '.counters | .mutants - (.byStatus.CompileError // 0) - (.byStatus.Ignored // 0) - (.byStatus.NoCoverage // 0)' "$timings")" \
  "$(jq '[.mutants[] | select(.executedTests > 0) | .id] | unique | length' "$timings")"
check "前の試行の追記を上書きしない" true "$(cmp -s "$work/strict-before.jsonl" "$strict_journal" && echo true || echo false)"
cp "$strict_report" "$work/strict-completed.json"
expect_refusal "完了した走行" "中断せずに終了済み" --resume "$token"
check "完了後の拒否で報告を変えない" true "$(cmp -s "$work/strict-completed.json" "$strict_report" && echo true || echo false)"

exit "$fail"
