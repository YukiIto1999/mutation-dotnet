# shellcheck shell=bash
# 競合で未判定になった変異の判定がつくまでの走らせ直し(検証の script が source して使用)
# 期限を超えた変異の対照の実行も予算に収まらないと機の混み具合のせいで判定できないとして Pending (unjudgedBy.contendedTimeout)
# これは期待した判定の誤りではなく製品の設計どおりの結果
# 未判定が全て競合由来の間だけ走らせ直して対照が予算に収まった回の判定を採用
# 他の理由の未判定は走らせ直さずそのまま照合へ回す扱い
# 未判定の件数が減らない走らせ直しが続いたら理由を出して失敗

# 未判定の件数が減らないまま続けてよい走らせ直しの回数
contention_patience=5

# 報告の未判定が一件以上あり全てが競合由来かどうかの判定
# $1: 走行の出力 directory
contended_only() {
  jq -e '.run.unjudged > 0 and .run.unjudged == .run.unjudgedBy.contendedTimeout' "$1/reports/timings.json" >/dev/null
}

# 競合由来の未判定だけが残る間の走らせ直し
# $1: 走行の出力 directory
# $2 以降: 同じ出力へ書く走らせ直しの command
# 判定の残りを示す終了コード 3 は失敗としない扱い
# 戻り値: 競合由来の未判定が無くなれば 0・走らせ直しが 0 と 3 以外で終わればその終了コード・件数が減らないまま続けば 1
# 最後の走らせ直しの終了コードを contention_status に格納(走らせ直さなければ変更なし)
settle_contended() {
  local output="$1" stalled=0 previous current status
  shift
  previous=$(jq '.run.unjudged' "$output/reports/timings.json")
  while contended_only "$output"; do
    echo "競合で未判定の変異 $previous 件: 対照の実行が予算に収まらなかったので走らせ直す"
    status=0
    "$@" || status=$?
    # shellcheck disable=SC2034 # source した script が読む変数
    contention_status=$status
    if [ "$status" != 0 ] && [ "$status" != 3 ]; then
      echo "FAIL 競合で未判定の変異の走らせ直しが終了コード $status で終わった"
      return "$status"
    fi
    current=$(jq '.run.unjudged' "$output/reports/timings.json")
    if [ "$current" -lt "$previous" ]; then stalled=0; else stalled=$((stalled + 1)); fi
    if [ "$stalled" -ge "$contention_patience" ]; then
      echo "FAIL 競合で未判定の変異が $contention_patience 回続けて減らない: 機が基準実行の時より遅いまま、変異のない対照の実行が予算に収まらない"
      jq -r '.files[].mutants[] | select(.status == "Pending") | .statusReason' "$output/reports/mutation-report.json"
      return 1
    fi
    previous=$current
  done
}
