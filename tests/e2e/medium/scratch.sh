# shellcheck shell=bash
# 検証の script が走行の間だけ使う作業先の片付け(source して使用)
# 並走の負荷でだけ起きる失敗は走らせ直すと消えるので失敗した走行の binlog と log と報告は残して場所を明示

# 成功して終われば作業先を消し失敗して終われば残す EXIT の trap の登録
# $1: 作業先の directory
discard_on_success() {
  # shellcheck disable=SC2064 # 作業先は登録した時の値で決定
  trap "$(printf 'finish_scratch "$?" %q' "$1")" EXIT
}

# 走行の終了コードによる作業先の片付け
# $1: 走行の終了コード
# $2: 作業先の directory
finish_scratch() {
  if [ "$1" = 0 ]; then
    rm -rf -- "$2"
  else
    printf '失敗した走行の作業先を残した: %s\n' "$2" >&2
  fi
}
