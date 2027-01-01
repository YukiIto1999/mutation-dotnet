#!/usr/bin/env bash
# 検出を確かめる対象は data source の列挙だけが通る変異と class と assembly(か collection)の hook だけが通る変異
# 5 基盤の strict と review で両方の変異を検出することの確認
# 前のテストが fixture の object に残した値で後のテストだけが失敗する変異も fixture の寿命を分けずに検出することの確認
# hook の値を確かめるテストは hook を起こしたテストだけを被覆とみなす誤りが未検出として現れるように class の最初を避けて配置
set -euo pipefail

fixture_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$fixture_dir/../../../.." && pwd)"
output_root="${1:-$fixture_dir/.mutation-output}"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
mkdir -p "$output_root"

fail=0
for framework in Mstest Nunit Xunit2 Xunit3 Tunit; do
  for mode in strict review; do
    out="$output_root/$framework-$mode"
    extra=()
    [ "$mode" = strict ] && extra=(--recheck)
    dotnet "$cli" run \
      --project "$fixture_dir/DataSource.Target/DataSource.Target.csproj" \
      --test-project "$fixture_dir/DataSource.$framework.Tests/DataSource.$framework.Tests.csproj" \
      --mode "$mode" "${extra[@]}" --operators BinaryOperatorMutator \
      --output "$out" > "$out.log" 2>&1 || { echo "FAIL $framework $mode run"; tail -5 "$out.log"; fail=1; continue; }
    # 一つの変異がその値を確かめるテストだけで検出されることの確認
    # ほかのテストによる検出は hook の失敗などの別の理由を示すもの
    while IFS='|' read -r original killer; do
      found=$(jq -r --arg o "$original" \
        '([.testFiles[].tests[] | { key: .id, value: .name }] | from_entries) as $names
          | [.files[].mutants[] | select(.original == $o)
              | [.status] + [.killedBy[]? | ($names[.] // "unknown:\(.)") | sub("\\(.*$"; "") | sub("\\s+$"; "") | sub("^.*\\."; "")] | join(" ")]
          | join(",")' \
        "$out/reports/mutation-report.json")
      [ "$found" = "Killed $killer" ] || { echo "FAIL $framework $mode の $original の変異が $killer で検出されない ($found)"; fail=1; }
    done <<< $'1 + 2|Seed_is_three\n40 + 2|Gate_is_42\n50 + 2|Shared_is_52\n60 - 60|Drift_stays_zero'
  done
done

[ "$fail" = 0 ] && echo "ok   data source と hook だけが通る変異を 5 基盤の strict と review で検出"
exit "$fail"
