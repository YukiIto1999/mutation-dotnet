#!/usr/bin/env bash
# 検証フィクスチャへ CLI を実行し、既知の期待判定と照合する
set -euo pipefail

fixture_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$fixture_dir/../../../.." && pwd)"
source "$fixture_dir/../contention.sh"
output_dir="${1:-$fixture_dir/.mutation-output}"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"

# apphost 自身を build や worker の dotnet host と誤認する経路を検査するため、SDK が渡す host path は外す。
# Nix の runtime は既定の探索先に無いので、導入済みの .NET 10 の所在を apphost へ渡す。
runtime="$(dotnet --list-runtimes | awk '$1 == "Microsoft.NETCore.App" && $2 ~ /^10\./ {gsub(/\[|\]/, "", $3); print $3 "/../.."; exit}')"
test -n "$runtime"
# shellcheck disable=SC2120 # 走らせ直しで settle_contended が引数を渡す
run_fixture() {
  env -u DOTNET_HOST_PATH DOTNET_ROOT="$(realpath "$runtime")" "${cli%.dll}" run \
    --project "$fixture_dir/Fixture.Target/Fixture.Target.csproj" \
    --test-project "$fixture_dir/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
    --output "$output_dir" "$@"
}
status=0
run_fixture || status=$?
[ "$status" = 0 ] || [ "$status" = 3 ] || exit "$status"
# 走らせ直しは確定した判定を継承し、競合で未判定の変異だけを判定する
settle_contended "$output_dir" run_fixture --with-baseline

report="$output_dir/reports/mutation-report.json"
timings="$output_dir/reports/timings.json"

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

check "mutants total"   19 "$(jq '.counters.mutants' "$timings")"
check "Killed"          15 "$(jq '.counters.byStatus.Killed // 0' "$timings")"
check "Survived"         1 "$(jq '.counters.byStatus.Survived // 0' "$timings")"
check "NoCoverage"       1 "$(jq '.counters.byStatus.NoCoverage // 0' "$timings")"
check "Timeout"          2 "$(jq '.counters.byStatus.Timeout // 0' "$timings")"
check "CompileError"     0 "$(jq '.counters.byStatus.CompileError // 0' "$timings")"
check "opposite boundary and loop both killed" 2 "$(jq '[.files[].mutants[] | select((.replacement == "value < 0" or .replacement == "i > n") and .status == "Killed")] | length' "$report")"

survived_line=$(jq -r '[.files[].mutants[] | select(.status == "Survived")][0].location.start.line' "$report")
check "Survived line (CoveredButUnasserted)" 11 "$survived_line"

nocover_line=$(jq -r '[.files[].mutants[] | select(.status == "NoCoverage")][0].location.start.line' "$report")
check "NoCoverage line (Untested)" 9 "$nocover_line"

timeout_line=$(jq -r '[.files[].mutants[] | select(.status == "Timeout")][0].location.start.line' "$report")
check "Timeout line (i += 1)" 20 "$timeout_line"

static_status=$(jq -r '[.files[] | .mutants[] | select(.static == true)][0].status' "$report")
check "static mutant status (Offset)" Killed "$static_status"

seed_status=$(jq -r '[.files[] | .mutants[] | select(.replacement == "basis / 2")][0].status' "$report")
check "static-init-only callee status (ComputeSeed)" Killed "$seed_status"

exit "$fail"
