#!/usr/bin/env bash
# 複数の target framework を持つ対象とテストで --framework の選択を確かめる
# 指定なしと build していない target framework は失敗になり、指定した target framework ごとに別の名前で、その target framework の compile とテスト assembly を検査する
set -euo pipefail

fixture_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$fixture_dir/../../../.." && pwd)"
output_root="${1:-$fixture_dir/.mutation-output}"
cli="${MUTATION_CLI_DLL:-$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}"
project="$fixture_dir/TargetFrameworks.Target/TargetFrameworks.Target.csproj"
test_project="$fixture_dir/TargetFrameworks.Target.Tests/TargetFrameworks.Target.Tests.csproj"
second_suite="$fixture_dir/TargetFrameworks.Second.Tests/TargetFrameworks.Second.Tests.csproj"
mkdir -p "$output_root"

fail=0

# 実行して、終了 status と端末への出力を残す
run() {
  local name="$1"
  shift
  set +e
  dotnet "$cli" run --project "$project" --test-project "${test_projects:-$test_project}" --output "$output_root/$name" "$@" \
    > "$output_root/$name.log" 2>&1
  local status=$?
  set -e
  echo "$status" > "$output_root/$name.status"
}

# 指定なしは、最初の target framework を黙って選ばず、build した target framework を添えて失敗にする
run unspecified
if [ "$(cat "$output_root/unspecified.status")" != 1 ]; then
  echo "FAIL 指定なしの終了 status が $(cat "$output_root/unspecified.status")"; fail=1
elif ! grep -q -- '--framework で選ぶ' "$output_root/unspecified.log" \
  || ! grep -q 'net9.0' "$output_root/unspecified.log" || ! grep -q 'net10.0' "$output_root/unspecified.log"; then
  echo "FAIL 指定なしの失敗が target framework の選択を求めていない"; tail -5 "$output_root/unspecified.log"; fail=1
else
  echo "ok   指定なしは target framework の選択を求めて失敗"
fi

# build していない target framework は失敗にする
run missing --framework net8.0
if [ "$(cat "$output_root/missing.status")" != 1 ]; then
  echo "FAIL net8.0 の終了 status が $(cat "$output_root/missing.status")"; fail=1
elif ! grep -q -- '--framework net8.0 を持たない' "$output_root/missing.log"; then
  echo "FAIL net8.0 の失敗が build していない target framework を名指ししていない"; tail -5 "$output_root/missing.log"; fail=1
else
  echo "ok   build していない target framework は失敗"
fi

# 二つの target framework を一回の走行で検査する
run both --framework net9.0,net10.0 --keep-work
status="$(cat "$output_root/both.status")"
timings="$output_root/both/reports/timings.json"
if [ "$status" != 0 ] || [ ! -f "$timings" ]; then
  echo "FAIL net9.0,net10.0 の終了 status が $status"; tail -10 "$output_root/both.log"; exit 1
fi

names=$(jq -c '[.targets[].name]' "$timings")
[ "$names" = '["TargetFrameworks.Target@net9.0","TargetFrameworks.Target@net10.0"]' ] \
  || { echo "FAIL 対象の名前が $names"; fail=1; }
failed=$(jq '[.targets[] | select(.failed)] | length' "$timings")
[ "$failed" = 0 ] || { echo "FAIL 判定に至らなかった対象が $failed 件"; fail=1; }

# net9.0 のテスト assembly は 1 件、net10.0 は 3 件のテストを持つ。取り違えれば件数が入れ替わる
tests9=$(jq '.targets[] | select(.name == "TargetFrameworks.Target@net9.0") | .tests' "$timings")
tests10=$(jq '.targets[] | select(.name == "TargetFrameworks.Target@net10.0") | .tests' "$timings")
[ "$tests9" = 1 ] && [ "$tests10" = 3 ] \
  || { echo "FAIL テスト件数が net9.0 で $tests9、net10.0 で $tests10"; fail=1; }

# net10.0 の compile にだけある Discounted の変異は、net10.0 の対象にだけ現れる
mutants9=$(jq '.targets[] | select(.name == "TargetFrameworks.Target@net9.0") | .mutants' "$timings")
mutants10=$(jq '.targets[] | select(.name == "TargetFrameworks.Target@net10.0") | .mutants' "$timings")
[ "$mutants9" -gt 0 ] && [ "$mutants10" -gt "$mutants9" ] \
  || { echo "FAIL 変異の件数が net9.0 で $mutants9、net10.0 で $mutants10"; fail=1; }

# 変異 assembly の置き場と報告の連番は target framework ごとに分かれる
for framework in net9.0 net10.0; do
  [ -f "$output_root/both/mutated/TargetFrameworks.Target@$framework/TargetFrameworks.Target.dll" ] \
    || { echo "FAIL $framework の変異 assembly が無い"; fail=1; }
done
ids=$(jq '[.files[].mutants[].id] | length' "$output_root/both/reports/mutation-report.json")
unique=$(jq '[.files[].mutants[].id] | unique | length' "$output_root/both/reports/mutation-report.json")
[ "$ids" = "$unique" ] && [ "$ids" = $((mutants9 + mutants10)) ] \
  || { echo "FAIL 報告の変異 id が $ids 件、うち一意が $unique 件"; fail=1; }

[ "$fail" = 0 ] && echo "ok   net9.0 と net10.0 をそれぞれの compile とテスト assembly で検査"

# 一つの対象に二つの suite を指定したときの判定の和と選んでいない framework の非 compile
MutationRejectNet10=yes test_projects="$test_project,$second_suite" run suites --framework NET9.0 --detection-matrix
status="$(cat "$output_root/suites.status")"
reports="$output_root/suites/reports"
if [ "$status" != 0 ]; then
  echo "FAIL 選んだ framework と複数 suite の終了 status が $status"; tail -10 "$output_root/suites.log"; exit 1
fi
if ! jq -e '.run.complete and (.targets | length == 1) and (.counters.tests == 2)' "$reports/timings.json" >/dev/null \
  || ! jq -e '.run.complete and (.targets | length == 2) and (.counters.tests == 2)' "$reports/suite-timings.json" >/dev/null; then
  echo "FAIL 一つの集約結果と二つの個別結果を得られない"; fail=1
fi
aggregate=$(jq '.counters.mutants' "$reports/timings.json")
separate=$(jq '.counters.mutants' "$reports/suite-timings.json")
[ "$aggregate" -gt 0 ] && [ "$separate" -eq "$((2 * aggregate))" ] \
  || { echo "FAIL 同じ変異を一件に束ねていない"; fail=1; }
jq -e '
  [.testFiles[].tests[].id] as $tests
  | ($tests | unique | length == 2)
    and any(.files[].mutants[]; .status == "Killed" and .matrixComplete and (.plannedTestIds | length == 2)
        and (.killedBy | length > 0) and all(.killedBy[]; . as $id | $tests | index($id) != null))
' "$reports/mutation-report.json" >/dev/null \
  || { echo "FAIL 集約した検出行列が両 suite の証拠を指していない"; fail=1; }
[ "$fail" = 0 ] && echo "ok   未選択の net10.0 を compile せず、net9.0 の二つの suite を個別に検査して集約"
exit "$fail"
