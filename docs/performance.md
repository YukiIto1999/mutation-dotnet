# 性能の測定

この文書は、mutation-dotnet の実行時間を測る保守者が、測定の手順と出力の場所を確かめるための手順書である。
測定値は版、対象、machine、負荷に依存するので、この文書には転記しない。
測るたびに、実行の出力を一時的な記録として扱う。
測定の script と合成対象の生成は `tests/performance/` が正本で、script を変える変更と同じ変更でこの文書を直す。
測定は検証の入口(`verify`、`verify-push`、`mutation-select`、`mutation-full`)に含まれず、SLO と退行の判定も持たない。

## 合成対象での比較

合成対象を決定的に生成し、mutation-dotnet と Stryker.NET を同じ対象へ実行して、実行時間と判定を比べる。

```bash
dotnet build Mutation.slnx
bash tests/performance/medium/run.sh
bash tests/performance/medium/run.sh --modules 4 --skip-stryker
```

一行目で CLI を build する。
二行目が既定の測定で、対象の生成、mutation-dotnet の既定の並列度での実行、並列度 1 での実行、Stryker.NET の実行の順に進む。
三行目は小さい対象で Stryker.NET を省く動作確認である。

必要なものは、.NET SDK、`python3`、`jq` である。
Stryker.NET は `.config/dotnet-tools.json` が版を固定し、script が `dotnet tool restore` で用意する。

| option | 意味 |
|---|---|
| `--modules N` | 生成する module 数。既定は 40 |
| `--concurrency N` | 比較の並列度。既定は論理コア数の半分 |
| `--skip-stryker` | Stryker.NET の実行を省く |

script は実行のたびに、リポジトリ直下の `work/performance/medium/` の `target/` と `results/` を作り直す。
`work/` は追跡されない作業場所なので、生成物と結果は commit に入らない。

| 出力 | 内容 |
|---|---|
| `work/performance/medium/target/` | 生成した合成 project |
| `work/performance/medium/results/summary.md` | wall time と、mutation-dotnet の段階別内訳と、Stryker.NET の判定別件数 |
| `work/performance/medium/results/ours-c<N>/reports/timings.json` | mutation-dotnet の段階別と変異別の実測 |
| `work/performance/medium/results/ours-c1/` | 並列度 1 の実行の出力 |
| `work/performance/medium/results/stryker-c<N>/` | Stryker.NET の報告 |

## 検出の突合

両者の `mutation-report.json` を、変異の行の範囲の重なりで突き合わせる。

```bash
python3 tests/performance/medium/compare_reports.py <mutation-dotnet の報告> <Stryker.NET の報告>
```

演算子の集合が違うので、変異ごとの一対一の対応は取れない。
`compare_reports.py` は、Stryker.NET が検出した変異の行の範囲に、mutation-dotnet の検出した変異の行の範囲が重ならない箇所を数える。
その箇所が一件でもあれば終了コード 1 になる。
行の範囲の重なりは粗い検査であり、変異の集合の等価や検出品質の同等を示さない。

## 実 project での測定

module ごとに project を分けた実 project へ、mutation-dotnet を順に実行し、module ごとの実測を表にまとめる。

```bash
bash tests/performance/large/real/run-modules.sh <結果の directory> "<project> <test-project>" ...
```

`--mutate` のような追加の option は、環境変数 `MUTATION_EXTRA_ARGS` で渡す。
結果の directory には、module ごとの出力と log、全 module の `summary.tsv` が書かれる。
結果の directory は呼び出し側が決める。
追跡されない場所を指定し、`work/performance/large/real/` の下を例とする。

## 実 project での対比較

実 project の固定 commit へ、mutation-dotnet と Stryker.NET を同じ条件で交互に cold 実行し、資源と変異ごとの判定を突き合わせる。

```bash
python3 tests/performance/paired/paired.py run <結果> --cli <Mutation.Cli.dll> --stryker <dotnet-stryker> \
  --repo <作業木> --revision <SHA> --project <csproj> --test-project <csproj> --mutate <ファイル> --stryker-test-runner mtp
bash tests/performance/paired/fluentresults.sh <結果> --cli <Mutation.Cli.dll> --stryker <dotnet-stryker> --pairs 3 --cpus 4-7
python3 tests/performance/paired/whole.py <結果> --cli <Mutation.Cli.dll> --stryker <dotnet-stryker> \
  --repo <作業木> --revision <SHA> --project <csproj> --test-project <csproj>
```

一行目が比較器である。組ごとに固定 commit を clone し直し、両製品を同じ絶対 path、同じ環境変数、同じ CPU の affinity で動かす。
所要時間、cgroup の CPU 時間、peak メモリを測り、編集後の文書全体の SHA-256 を鍵に、両製品の変異の判定を突き合わせる。
奇数番目の組と偶数番目の組で、先に走る製品を入れ替える。
`--product-args` は mutation-dotnet だけに足す引数で、判定を継承する option は受け付けない。`--dry-run` は command と plan を表示して終える。
`<結果>` は、clone した対象へ外の `Directory.Build.props`、`Directory.Packages.props`、`global.json`、`NuGet.config`、`.editorconfig` が及ばない場所に置く。及ぶ場合、比較器は走らせずに止まる。例えばこのリポジトリの中は、自前の設定を持たない対象には使えない。
二行目は、FluentResults 695e9189 の本体全 20 文書を対象にした作業負荷である。対象を `work/performance/paired/FluentResults` へ clone し、`--mode`、`--concurrency`、`--product-args` を比較器へ渡す。対象は net8.0 なので、`DOTNET_ROOT` は .NET 8 の runtime を持つ必要がある。
三行目は、範囲を指定しない project 全体へ、両製品を既定の設定で一回ずつ走らせる作業負荷である。変異ごとの突き合わせをしないので、一回の組は観測であり、条件を揃えた速度比ではない。

Stryker.NET は比較する版の apphost を渡す。`.config/dotnet-tools.json` の版とは別に、`dotnet tool install dotnet-stryker --version <版> --tool-path <directory>` で用意できる。
資源の上限は呼び出し側が与える。例えば `systemd-run --user --scope -p CPUQuota=200% -p MemoryMax=4G -- bash tests/performance/paired/fluentresults.sh …` とする。

| 出力 | 内容 |
|---|---|
| `<結果>/plan.json` | commit、SDK、両製品の素性、affinity、cgroup の上限 |
| `<結果>/runs/p<組>-<製品>/record.json` | 一走行の所要時間、CPU 時間、peak メモリ、判定別件数 |
| `<結果>/pairs/p<組>.json` | 一組の変異ごとの突き合わせ |
| `<結果>/summary.json` | 組ごとの比と、mutation-dotnet を Stryker.NET で割った比の中央値 |
| `<結果>/<製品>/record.json` | `whole.py` の一走行の記録 |

## 合成対象の設計

合成対象は `tests/performance/medium/generate_target.py` が生成する。
同じ引数なら同じ project になる。
判定の妥当性を測れるよう、次の変異を意図して織り込む。

- 生存する変異として、assert をしない実行だけのテストを持つ method と、境界の等価変異になる比較を置く。
- 被覆なしの変異として、どのテストも呼ばない method を置く。
- timeout の変異として、`while` の加算が無限ループになる method を、10 module に一つの割合で置く。

テストは全て決定的で、I/O と時刻に依存しない。
生成先の root には独自の `Directory.Build.props` を書き、リポジトリの root にある analyzer 構成と central package management を、生成物が継承しないようにしている。
