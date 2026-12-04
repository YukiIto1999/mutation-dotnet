#!/usr/bin/env bash
# FluentResults 695e9189 の本体全 20 文書を、mutation-dotnet と Stryker.NET で交互に cold 実行して突き合わせる
# usage: fluentresults.sh RESULTS --cli CLI --stryker STRYKER [--mode strict|review] [--pairs N] [--cpus LIST]
#                         [--concurrency N] [--first product|stryker] [--product-args 'ARGS']
# 対象は net8.0 なので、DOTNET_ROOT が .NET 8 の runtime を持つこと。資源の上限は呼び出し側が systemd-run などで与える
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../../.." && pwd)
results=${1:?結果の directory}
shift
cli='' stryker='' mode=strict pairs=1 cpus='' concurrency=2 first=product extra=''
while [[ $# -gt 0 ]]; do
  case "$1" in
    --cli) cli=$2; shift 2 ;;
    --stryker) stryker=$2; shift 2 ;;
    --mode) mode=$2; shift 2 ;;
    --pairs) pairs=$2; shift 2 ;;
    --cpus) cpus=$2; shift 2 ;;
    --concurrency) concurrency=$2; shift 2 ;;
    --first) first=$2; shift 2 ;;
    --product-args) extra=$2; shift 2 ;;
    *) echo "fluentresults.sh: 不明な引数 $1" >&2; exit 2 ;;
  esac
done
if [[ -z $cli || -z $stryker ]]; then
  echo "fluentresults.sh: --cli と --stryker を指定する" >&2
  exit 2
fi

repo=${FLUENTRESULTS_REPO:-$root/work/performance/paired/FluentResults}
rev=695e9189ab7f9a1584eee1d96ed722f264b35f60
if [[ ! -d $repo/.git ]]; then
  git clone --quiet https://github.com/altmann/FluentResults.git "$repo"
fi
git -C "$repo" cat-file -e "$rev^{commit}"

mutate=()
while IFS= read -r name; do
  mutate+=(--mutate "${name#src/FluentResults/}")
done < <(git -C "$repo" ls-tree -r --name-only "$rev" src/FluentResults | grep '\.cs$')
cpu_args=()
if [[ -n $cpus ]]; then
  cpu_args=(--cpus "$cpus")
fi

exec python3 -B "$here/paired.py" run "$results" --repo "$repo" --revision "$rev" \
  --project src/FluentResults/FluentResults.csproj --test-project src/FluentResults.Test/FluentResults.Test.csproj \
  --framework net8.0 "${mutate[@]}" --cli "$cli" --stryker "$stryker" --stryker-test-runner vstest \
  --product-args="--mode $mode $extra" "${cpu_args[@]}" --concurrency "$concurrency" --pairs "$pairs" --first "$first" --timeout 4000
