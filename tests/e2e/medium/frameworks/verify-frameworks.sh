#!/usr/bin/env bash
# 同一 target を 4 つのテスト基盤で検査して判定が一致し実行した変異を全て証明付き共有実行で判定することの確認
# 直列の対照を並列の対照で測った所要時間の合計が短い test class から順に class の中では短い単位から順に一度で採れることも確認
# class の順に走らせない TUnit では短い単位から採れることの確認
set -euo pipefail

fixture_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$fixture_dir/../../../.." && pwd)"
output_root="${1:-$fixture_dir/.mutation-output}"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
mkdir -p "$output_root"

# 証明付き共有実行を確かめる走行の回数の上限
# 機が混んで直列の対照や walk の一歩が期限を超えると製品は証明をあきらめて変異を新規 process に回す挙動 (判定は同一)
# その回り道だけを見分けられないのでどの回でも回るときだけ失敗にし回るたびに製品の挙げた理由を出力
# 状態の変化のように決まって回る原因がある場合は全ての回で回り道
walk_attempts=3

declare -A counts
fail=0
for framework in Nunit Mstest Tunit Xunit; do
  out="$output_root/$framework"
  for attempt in $(seq "$walk_attempts"); do
    # 前の回の保存から判定を継承すると証明の形が残らないので毎回空の出力先から走行
    rm -rf "$out"
    dotnet "$cli" run \
      --project "$fixture_dir/Frameworks.Target/Frameworks.Target.csproj" \
      --test-project "$fixture_dir/Frameworks.$framework.Tests/Frameworks.$framework.Tests.csproj" \
      --evidence --output "$out" > "$output_root/$framework.log" 2>&1 || { echo "FAIL $framework run"; tail -5 "$output_root/$framework.log"; fail=1; continue 2; }
    # 実行した変異が新規 process に回らないことの確認
    # TUnit で engine が書き換える登録の型を状態に含めた場合に回るのは実行した変異の全て
    isolated=$(jq '[.files[].mutants[] | select(.status == "Killed" or .status == "Survived") | select(.proof != "walk")] | length' "$out/reports/mutation-report.json")
    [ "$isolated" != 0 ] || break
    echo "$framework の実行した変異のうち $isolated 件が証明付き共有実行で判定されていない ($attempt/$walk_attempts 回目)"
    grep -E '^(理由 \(|直列の対照を使えず)' "$output_root/$framework.log" || true
  done
  counts[$framework]=$(jq -c '{m:.counters.mutants,k:(.counters.byStatus.Killed//0),s:(.counters.byStatus.Survived//0),n:(.counters.byStatus.NoCoverage//0),c:(.counters.byStatus.CompileError//0)}' "$out/reports/timings.json")
  echo "$framework: ${counts[$framework]}"
  evidence="$out/reports/$(jq -er .run.evidencePath "$out/reports/mutation-report.json")"
  names=$(jq -c '[.testFiles[].tests[] | {(.runtimeId): .name}] | add' "$out/reports/mutation-report.json")
  jq -ne --argjson names "$names" --arg framework "$framework" '
    [inputs | . + {worker: input_filename}] | group_by([.worker, .seq]) | map(add | select(.request.cmd == "serial-control"))
    | length == 1 and .[0].response.kind == "serial-controlled" and any(.[0].request.costsMs[]; . > 0)
      and (.[0] | ([.request.testIds, .request.costsMs] | transpose | map({(.[0]): .[1]}) | add) as $costs
        | [.response.units[] | {ms: (map($costs[.]) | add), calc: ($framework != "Tunit" and ($names[.[0]] | test("(^|[.])Add_")))}]
        | length > 1 and map(.ms) == (group_by(.calc) | map(map(.ms) | sort) | sort_by(add) | add))' "$evidence"/*/*.jsonl >/dev/null ||
    { echo "FAIL $framework の直列の対照が、所要時間の短い class と単位の順に一度で採れていない"; fail=1; }
  [ "$isolated" = 0 ] || { echo "FAIL $framework の実行した変異のうち $isolated 件が、$walk_attempts 回とも証明付き共有実行で判定されていない"; fail=1; }
done

[ "$fail" = 0 ] || exit 1
[ "${counts[Nunit]}" = "${counts[Xunit]}" ] || { echo "FAIL NUnit と xunit の判定が一致しない"; fail=1; }
[ "${counts[Mstest]}" = "${counts[Xunit]}" ] || { echo "FAIL MSTest と xunit の判定が一致しない"; fail=1; }
[ "${counts[Tunit]}" = "${counts[Xunit]}" ] || { echo "FAIL TUnit と xunit の判定が一致しない"; fail=1; }
killed=$(jq '.counters.byStatus.Killed // 0' "$output_root/Xunit/reports/timings.json")
compile_err=$(jq '.counters.byStatus.CompileError // 0' "$output_root/Xunit/reports/timings.json")
nocov=$(jq '.counters.byStatus.NoCoverage // 0' "$output_root/Xunit/reports/timings.json")
[ "$killed" -gt 0 ] || { echo "FAIL Killed が 0"; fail=1; }
[ "$nocov" -gt 0 ] || { echo "FAIL NoCoverage が 0"; fail=1; }
[ "$compile_err" = 0 ] || { echo "FAIL CompileError が $compile_err"; fail=1; }
[ "$fail" = 0 ] && echo "ok   4 基盤の判定が一致し、実行した変異を全て証明付き共有実行で判定"
exit "$fail"
