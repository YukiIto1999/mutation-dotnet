[English](README.md) | [日本語](README.ja.md)

# mutation-dotnet

mutation-dotnet は、C# のソースに変異を加え、どのテストがその変異を検出できるかを調べる .NET ツールである。通常の式は一括コンパイルし、個別のビルドが必要な変異はソースに直接適用する。既定では変異ごとにテストプロセスを分ける。

## mutation-dotnet が解決すること

mutation testing では、変異のコンパイル、テストホストの起動、無関係なテストの実行に時間がかかる場合がある。
mutation-dotnet は、次の機構で繰り返す処理を減らす。

- 通常の式は Roslyn compilation を共有し、実行時に変異を切り替える。
  公開定数などの単体ビルドが必要な候補と一括コンパイルに失敗した候補は、ソースを一か所ずつ書き換えて判定する。
  同じ対象の単体候補は、元版のビルドとテストを一度だけ実行して共有する。その前に、元版のビルドが使った `csc` と同じ Roslyn を読み込んだ検査器が、対象の source generator と analyzer と抑止器を使って記録どおりの compilation に編集を当て、ビルドを失敗させる error が出た編集を `CompileError` とする。検査器が元版の `csc` の出力を byte 単位で再現できれば、既定の引数の変更で変わる呼び出し側のように、編集で出力が変わる対象からテストまでの project も作り直す。その assembly を、配備済みのテスト出力の隣に置いた写しに差し替えてテストするので、作業領域の複写も SDK のビルドも要らない。写しは `--strict-concurrency` の数だけ置き、先に全ての写しで元版のテストを同時に実行する。出力のディレクトリの名前や固定のポートに依るテストなどが失敗する対象では、ビルドして判定する。変わる assembly の全ては作り直せない編集は、対象ごとに一つの作業領域で一件ずつ増分ビルドする。対象ごとに、検査器が拒否した件数、差し替えた件数、増分ビルドに回した件数とその理由を表示する。
- 既定の `strict` は元の DLL と変異を無効にした DLL で対照テストを行う。続けて全テストを短い単位から順に直列に流し、順とテストごとの被覆を記録する。単位はテスト一件か同じ class の短い数件で、fixture か class の hook を共有する class か collection は全体で一単位とする。変異はこの順をたどる一つの常駐プロセスで判定する。被覆する単位を元と同じ事前状態から走らせ、失敗すれば検出、成功した上にプロセスの状態が事前に戻れば生存とする。変異がなくても状態を書き換える単位では変異を走らせず、残りの単位の失敗だけを検出とする。そのうえで検出のなかった変異と、static 初期化中や単位の外での到達、単位をまたいで共有する fixture や hook などで証明できない変異は、変異ごとに新規プロセスで全テストを要求する。検出行列を要求した場合は証明付きの共有実行を使わない。
  `--strict-concurrency N` を指定しない限り、別の変異のテストは同時に走らせない。次の変異の新規プロセスは、前の変異の実行中に起動してテストの発見まで済ませておく。`review` はこの照合なしに並列実行、ホストの再利用、被覆による選択を許す。
- RelationalPatternMutator が関係 pattern の演算子を交換する。成立するか、`switch` 式の網羅性を保つか、結果が変わり得るかは compiler の束縛で決める。
- 過去の判定を再利用するのは、`--with-baseline` で記録対象の入力がすべて一致した場合に限る。`strict` では継承した判定の 1 割を実行し直して照合する。
  閉包は、compiler の引数、全ソース、参照する assembly、analyzer と generator、additional file、analyzer config、resource、テストの directory、engine と compiler の版、実行環境、設定である。
  `review` では全ての入力が一致すると、build と対象の準備後に、生成、baseline、変異の実行を省ける。差があれば、mutant を再判定する。
  単体の source のビルドで得た判定は、テストと参照先の project が変わっていないことも条件にする。
  閉包が網羅しない範囲は [docs/limitations.md](docs/limitations.md) にある。

2026 年 8 月に、現行より前の版で実測した結果として、21 module・2,921 mutants の実プロジェクトの全実行は 4 分 21 秒で完了し、compile error の mutant は 0 件だった。
約 18,000 mutants の別対象では、無変更の再実行が snapshot 継承により 32 秒で完了した。
これらの値は現行の版で再測定していない。
測定の手順は [docs/performance.md](docs/performance.md) にある。

## 動作要件

- .NET SDK 10 以降が必要で、本リポジトリの `devenv shell` は SDK 10 を用意する。より新しい SDK だけがある機では、ツールはその SDK の runtime で動く。
- Linux では `setsid`、`/bin/sh`、`/proc` が必要である。対象の build と、単体ソース経路のテストのプロセスは、それぞれ専用のプロセスグループで動く。そのグループに残る子孫は終了時に停止する。自ら別グループやセッションへ移るプロセスまでは隔離しない。
- 隣接する [typemodeling-dotnet](../typemodeling-dotnet) の checkout は、ツール自体をソースからビルドするときだけ必要である。
- 対象 project は SDK-style の .NET project で、net8.0 と net10.0 で実測確認済みである。
  worker が net8.0 以降の .NET プロセスのため、.NET Framework は対象外である。
- テスト基盤は、xunit v2(in-process front controller)、TUnit と xunit v3(Microsoft.Testing.Platform 1.x と 2.x)、NUnit と MSTest(VSTest adapter の in-process 実行)に対応する。

## 利用を始める

```bash
dotnet build Mutation.slnx
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project path/to/Target.csproj \
  --test-project path/to/Target.Tests.csproj \
  --output .mutation-output
```

ローカルのパッケージを別のリポジトリで使うには、ソース側で `dotnet pack src/Mutation.Cli -c Release -o <feed>` を実行する。利用側に tool manifest がなければ `dotnet new tool-manifest` で作り、`dotnet tool install --local mutation-dotnet --source <feed>` で導入する。`--source` は設定済みの取得元を全て置き換えるので、別の取得元にある同名のパッケージを取り込まない。実行コマンドは `dotnet mutation run`。worker と compiler の検査器は同じパッケージに含まれ、常駐サービスは不要である。

module ごとに project を分けている場合は、対を `,` 区切りで並べて一度に渡す。
対象は build を共有し、報告も一つにまとまる。
`--changed-lines` か `--mutate` を指定した走行では、先に production の project を build せずに評価し、変異を作りえない対象をその build から外す（[変更による選別](#変更による選別)を参照）。

```bash
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project core/a/A.csproj,core/b/B.csproj \
  --test-project core/a/tests/A.Tests.csproj,core/b/tests/B.Tests.csproj \
  --output .mutation-output
```

対象の一件が失敗しても残りの対象は検査を続け、中断した対象は要約と `timings.json` に残る。
終了コードは 1 になる。

## オプション

| option | 意味 |
|---|---|
| `--project PATHS` | 変異対象 project。`,` 区切りで複数 |
| `--solution PATH` | `.sln` か `.slnx`。各テスト project を、それが直接参照する solution 内の非テスト project 全てと組にして検査する。`--project` と `--test-project` の代わりに使う。`--framework` を併せると、各テスト project をその中で自分が持つ TFM で検査する |
| `--test-project PATHS` | 各対象に一つずつ同順に指定するか、一つの対象に複数のテスト project を指定する。後者は同一変異を一件に集約し、各 suite の結果も別に保存する |
| `--framework TFMS` | テスト project の TFM を `,` 区切りで指定する。複数 TFM を持つテスト project では必須。コンパイルは絞るが、SDK の restore 対象は変えない |
| `--mode strict\|review` | 既定の `strict` は二つの対照の後、小さなテストの単位で直列の対照と証明付きの共有実行を行い、証明できない変異は新規プロセスで全テストを実行。`review` は被覆による選択、ホストの共有と過去の判定の再利用を許す |
| `--prior-killers-first` | `review` 専用。順序によらず独立に実行できるテストで、前回の検出テストを先に試す |
| `--concurrency N` | `review` の worker の並列数。既定は論理コア数の半分。変異ごとの隔離プロセスも同時に最大 N + 1 件（lane ごとの一件と、先に起動する一件）。Linux では、テストの process がその数だけ入る空きメモリが無い間は、これより少なく走る |
| `--strict-concurrency N` | `strict` 専用。同時に検査する変異の数 (既定 1)。テストが固定のファイル・ポート・DB を共有しない場合に限って上げる。engine はこれを確かめない |
| `--configuration NAME` | build 構成。既定 Debug |
| `--output DIR` | 報告、判定の保存、中間物を置くディレクトリ。既定は `.mutation-output`。同時に使える `run` は一つで、使用中のディレクトリを指定した `run` はビルドの前に終了コード 1 で止まる。並べて走らせるときは、走行ごとに分ける |
| `--mutate GLOBS` | 変異対象の glob。project directory 相対、`!` で除外、`,` 区切り |
| `--since REF` | git の基点から変わったものを候補の選択に使う(作業木と `REF` の差分と、未追跡ファイル、削除、移動)。対象へ届く変更があれば、その対象の production の全範囲を候補にし、何にも届かない変更なら何も選ばない。[変更による選別](#変更による選別)を参照 |
| `--changed-lines` | `--since REF` とともに指定し、明示した部分集合として、変わった production の変更行に報告範囲が重なる mutant だけを生成し、変更が届くその他の関係は未分析として記録する。影響範囲の分析ではない。差分を取得できなければ失敗し、変更ごとの実行で生成が 0 件なら成功 |
| `--break-at SCORE` | mutation score がこの値未満なら終了コード 2 |
| `--operators NAMES` | 指定した演算子だけを実行する。明示指定用の `CopyOmissionMutator` は初期化子でのメンバーの転記漏れ、`KeySelectorMutator` は LINQ のキー選択で辞書の値のメンバーと辞書のキーを取り違える欠陥を検査する。`reference` でも指定できる |
| `--ignore-operators NAMES` | 除外する変異演算子の名前。例 `LiteralMutator`。`,` 区切り |
| `--ignore-methods NAMES` | 呼び出しとその引数を変異させない method 名。例 `LogInformation`。`,` 区切り。呼び出しの受信側は変異させる。`await` する呼び出しの連なりは、すべての呼び出しを指定したときだけ外す。`WaitAsync` だけの指定では `await SaveAsync(x).WaitAsync(token)` は外れない |
| `--validate-survivors` | `review` 専用。共有 worker で生存した mutant を新規プロセスで再検証する。`strict` の生存は証明付き共有実行か新規プロセスで確かめるので、揺れを確かめるには `--recheck` を使う |
| `--exclude-static` | `strict` ではソース上の static 初期化文脈の変異を `Ignored` にする。`review` では、テスト外や初期化中に実行された変異も除外する |
| `--with-baseline` | 同じ出力先の前回の走行の確定判定を、入力・実行条件が一致すれば再利用する。前回は、終えた走行でも止まった走行でもよい。単体の source build で判定した変異も含む。`strict` は対照を毎回実行し、継承した判定から無作為に 1 割 (最低 1 件) を実行し直して、一件でも食い違えば全件を実行する。旧判定方針の結果は継承しない |
| `--recheck` | 実行で判定した変異を、テストの順を逆にした新規プロセスで判定し直す。検出の有無が揺れた変異は理由付きの Pending にして score から外す |
| `--exclude-test-trait TRAITS` | 条件に合う trait を持つテストを、基準実行、被覆、変異の検査、単体ソースの判定のどれからも除く。`key` は trait の key に(TUnit の `[Category("Medium")]` の key は `Medium`)、`key=value` は key と値の組に合う(TUnit の `[Property("Size","Large")]`、xUnit の `[Trait("Size","Large")]`、VSTest adapter の trait)。大文字と小文字を区別し、`,` で区切る。除いたテストだけが検出する変異は、そのテスト抜きで判定する。条件は `--with-baseline` の同一性に入り、別の条件で保存した判定は継承しない。VSTest の project の単体ソースの判定はテストを選べないので `Pending` で終わる |
| `--omit-ignored GLOBS` | 単体ソースの判定で、ビルドとテストが読まない Git の無視対象を宣言する。ビルドの生成先と道具の出力先は宣言しなくてよい。現在の directory 相対の glob で、`**` は任意の数の区画、`*` は一つの区画の中に合い、`,` で区切る。無視対象自身か祖先が合えば省く。宣言の真偽は確かめない。`reference` でも指定できる。例 `.devenv,.direnv,node_modules,reports` |
| `--checkpoint` | ビルド後に今回の走行の再開用トークンを発行する |
| `--resume TOKEN` | 中断した走行と引数・入力が一致することを照合し、元の判定を流用せず検査し直す |
| `--detection-matrix` | 最初の失敗で打ち切らず全失敗を記録し、過去の verdict は継承しない |
| `--evidence` | `run.evidencePath` が指す報告内の directory に worker ごとの要求・応答・停止理由を JSON Lines で保存する。ローカル path とテスト ID を含むため共有前に内容を確認する |
| `--keep-work` | 終えた走行の binlog、計装した DLL、テストホストの出力も残す。通常は報告と、そこから参照する証跡と、判定の保存だけが残る。失敗した走行と未判定の変異が残った走行は中間物を残し、その場所を表示する。再開対象と証跡を指定した走行は常に中間物を残す |

再利用は、installed runtime を固定し、捕捉した compilation、テスト出力、実行環境だけで判定が決まるテストに限って使う。
実行時に読む fixture は test 出力へ含め、それ以外の file、network、時刻に依存するテストでは `--with-baseline` を付けず毎回判定する。
環境変数と作業 directory は hash として同一性に含め、平文では保存しない。
`INVOCATION_ID`、`SSH_CONNECTION`、`SHLVL` のように起動した session だけを名指す変数は、テストに渡さず、同一性にも含めない。
一件も継承できなかった走行は、保存がないのか、環境や設定が違うのか、ソースやテストが違うのかを表示する。
worker の配備物と、`TestResults` 配下を含むテストの実行時 file は同一性に含め、engine が所有する作業 directory だけを除外する。
その除外でテスト assembly まで隠れる場合は再利用しない。

## レポート

console 要約に加え、`<output>/reports/` へ 3 ファイルを書き出す。

- `mutation-report.json` は mutation-testing report schema の報告で、mutation-testing-elements で表示できる。
- `mutation-report.sarif` は code scanning 向けの SARIF 2.1.0 で、生存と未被覆の変異を warning、判定を確定できなかった変異を note として載せる。
- `timings.json` はフェーズ別と mutant 別の実測時間で、ボトルネック分析に使う。

`mutation html --report <output>/reports/mutation-report.json > report.html` は、テストを再実行せず、ブラウザでオフラインで開ける HTML を生成する。

`engine: source` の変異はソースを一か所だけ書き換え、変わる assembly を利用側まで作り直して判定する。`sourceEvidence` は報告ディレクトリから個別のテスト結果への相対パスである。被覆を計測していない経路では `coveredBy` を出さない。
全候補が単体ビルドを必要とし、MTP の TRX 拡張が 2.2.3 または 2.5.1 なら、worker はテストの UID を発見するだけで終了する。配備済みのテストを別プロセスで実行し、発見済みの全 UID の成功を確認する。一件でも欠けるか失敗すれば、変異ビルドを始めず理由を報告する。

隔離した作業領域には、指定した Git の root にある追跡ファイルと無視されていない未追跡ファイルを複写する。
無視対象は複写しない。
そのうち、MSBuild が評価した生成先、プロジェクトのディレクトリにある `bin`・`obj`・`TestResults`、`--output` で指定した出力先、`.mutation-output` という名前のディレクトリは、clean と clone で失われる場所なので宣言なしで省く。生成先に手で置いた fixture も複写されない。
それ以外の無視対象があれば、パスを示して判定を拒む。
root より上の directory にある `Directory.Build.props`、`nuget.config`、`.editorconfig` などを元のビルドだけが読む配置でも、パスを示して判定を拒む。root の直下の同じファイルで探索が終わるもの (`.editorconfig` は `root = true`) は、外側に何があってもよい。
`--output` の下の追跡していないファイルは、無視対象でなくても複写しない。
秘密でない fixture は無視対象から外し、ビルドとテストが読まない無視対象は `--omit-ignored` で宣言し (例 `.devenv,node_modules`)、それ以外の無視対象や報告は root の外へ移すか、必要な入力だけを含む作業木でやり直す。
宣言した glob は利用者の申告として根拠を確かめずに省くので、テストが読むパスを宣言すると判定を誤り得る。
宣言は `reference/result.json` の `omittedIgnored` に残り、`--with-baseline` の同一性にも入る。
宣言に合わない無視された directory の中に合うパスがあり得るときは中身を一件ずつ確かめるので、拒否の診断はその中のパスを示すことがある。
この確認はテストをサンドボックス化せず、root の外のファイルに依存しないことも証明しない。

一件だけ再現するには `dotnet mutation reference --project Target.csproj --test-project Tests.csproj --list` で候補を確認し、`--list` を `--mutant '<referenceKey>'` に置き換える。
鍵は行番号だけでなく文書内容と編集箇所を識別する。
`reference/result.json` に元の結果と変異後の結果が残る。
別の作業木も必要なら `--root`、MTP で特定のテストだけを再現するなら `--test-uid` を指定する。
`--test-uid` に渡すのは走行レポートの MTP `runtimeId` であり、表示名でも、文字列 UID から TRX が作った GUID でもない。対応する TRX 拡張は 2.2.3 と 2.5.1。元版と変異版の双方で、結果の識別子が要求した集合と一致しなければ判定しない。

`killedBy` と `coveredBy` は runner のテスト ID で、`testFiles` に表示名との対応がある。変異が増やしたテストが検出したときは、そのテストも `runtimeId` を付けずに `testFiles` に載る。
`coveredBy` は不活性な基準実行で観測した被覆である。`strict` の一括対照で到達したが個々のテストには帰属できない場合、空配列ではなく項目自体を省く。
`--detection-matrix` では `plannedTestIds` が要求したテスト、`notRunTestIds` が結果を得られなかったテスト、`testsCompleted` が完了した件数を表す。

二つの報告は、走行が全 mutant の判定を確定したかを示す `run` を持つ。
`state` は、全対象が判定に至り全 mutant の判定が確定していれば `completed`、そうでなければ `interrupted`、`failed`、`unjudged` のいずれかである(この順に優先する)。
`interrupted` は取り消しを受けた走行、`failed` は取り消し以外の理由(build、対象の特定、生成、基準実行の失敗)で判定に至らなかった対象がある走行、`unjudged` は判定のない mutant が残った走行である。
`complete` は `completed` のときだけ真で、`unjudged` は判定のない mutant の件数、`unjudgedBy` はその理由別の内訳(`notRun`、`interrupted`、`contendedTimeout`、`runnerFailure`、`unstable`、`inputsChanged`)、`interruptedTargets` は取り消しで止まった対象の名前、`failedTargets` は判定に至る前に失敗した対象の名前(`failureReasons` がそれぞれの失敗の種類と詳細を持つ)、`emptyTargets` は変異が一件も無いまま判定に至った対象である。
変異 0 件は合格を意味しないので、`emptyTargets` の項目は build したかどうかの `built` と理由の `reason` を持つ。
`no-changed-source` と `outside-mutate-scope` は build から外した対象、`no-impact` は `--since` の基点から何も変わっていない対象、`no-mutant-on-changed-lines` は変更行に変異できる箇所が無い対象、`no-mutable-code` は `--mutate`、`--ignore-operators`、`--ignore-methods` を適用した範囲に変異できる箇所が無い対象である。
判定のない mutant は status が `Pending` で、`statusReason` を持つ。
`CompileError` の mutant の `statusReason` は、build を失敗させた診断を示す。
検出にも未検出にも数えないので、mutation score の母数に入らない。

走行の間は、検査している project の build や clean をしない。
走行は、変異ごとに判定を確定する前に、配備済みのテスト出力の内容を始めたときの内容と照合する。ソースから build する変異では、ソースと参照も照合する。
置き換わる前に確定した判定は残し、それより後の変異は `Pending` として `unjudgedBy.inputsChanged` に数え、置き換わったファイルの名前を理由に書く。最初の判定より前に置き換わった対象は `InputsChanged` で失敗する。
変異を生成した後のソースの編集は、一括コンパイルした変異の判定に影響しない。同じ内容での書き直しは置き換わりに数えない。
ファイルの変更を終えてから `run` をやり直す。

判定方針の第2版（`run.scorePolicyVersion`）では、元の DLL と変異を全て不活性にした DLL で、同じテストが成功することを前提とする。
どちらかで一件でもテストが成功しなければ、その対象は失敗とし、単体の source build で判定する変異も含めて一件も判定せず、終了コードを 1 とする。変異のもとでの失敗を、元からの失敗と見分けられないためである。成功しなかったテストの名前は `failureReasons` に書く。
応答の欠落と、どのテストが落ちたか分からない失敗は検出の根拠にせず、該当する変異は `Pending` として `unjudgedBy.runnerFailure` に数え、終了コードを 3 とする。
応答を返さず終了した worker は、変異のない同じテストが新規 process で全て成功し、変異の下でテスト列を半分ずつ走らせて落とすテストを一件に絞れたときだけ、そのテストによる `Killed` とする。絞れなければ `Pending` として `unjudgedBy.runnerFailure` に数える。
落とすテストを特定せずに worker の異常終了を検出に数えた旧版のスコアとは合算しない。

全対象の build が失敗した場合も、前回の報告を失敗した走行の報告で置き換える。
前回の成功した報告を、今回の結果として残さない。

`--since` の走行では、`run.selection` が対象ごとの項目を持つ。
`scope`(`full-production`、`changed-lines`、`no-impact`)、範囲を決めた `reasons`(関係と file)、明示した `--changed-lines` の部分集合が外した `unanalysed` の関係である。
[変更による選別](#変更による選別)を参照。

## 走行の中断

`run` は `SIGINT`、`SIGTERM`、`SIGHUP` を受ける。
最初の信号で走行を取り消し、実行中の worker を止め、新しい mutant に取りかからず、確定した判定を `run.state` を `interrupted` にして `mutation-report.json` と `timings.json` に書く。
信号を受けたときに実行していた mutant と、取りかからなかった mutant は `Pending` で、`statusReason` がどちらかを示す。
判定に至らなかった対象は `run.interruptedTargets` に載る。
二度目の信号は、process を直ちに終える。
最初の信号から 1 秒以内に届いた信号は、同じ要求とみなす。`timeout` のように、一度の停止を子 process とその group へ二重に送る監視があるためである。
build と mutant の生成は、取り消しの要求を受けても終えるまで走る。

走行を `--checkpoint` 付きで始めると、ビルド後に `checkpoint token:` が表示される。中断したら、同じ出力先と引数で `--checkpoint` を `--resume TOKEN` に置き換える。使用中・終了済み・不明なトークン、引数や捕捉した入力の不一致は拒む。入力を捕捉する前の中断には使えない。

`resume: fresh-recheck` は、走行の識別子は保つが、判定は継承しないという意味である。外部ファイルや時刻が以前と同じだとは証明できない。`strict` では対照とテスト名簿を取り直し、確定済みだった変異も再判定する。各試行の途中記録は `<output>/work/continuations/<token>/attempt-*/work/` に分けて残す。

確定した判定を活かして続けるには `--with-baseline` を使う。どの走行も判定が確定するたびに保存するので、`--checkpoint` を付けずに始めた走行が中断や強制終了で止まっても、同じ command に `--with-baseline` を足せば確定済みの判定を継承して残りを検査する。`strict` では継承した判定の 1 割を実行し直す。`--checkpoint`・`--resume` とは併用できず、`--detection-matrix` の走行は判定を継承しない。

| `run` の終了コード | 意味 |
|---|---|
| 0 | 全 mutant の判定が確定し、対象の失敗がなく、score が `--break-at` を満たす |
| 1 | 対象が失敗した、または引数か build が誤っている |
| 2 | mutation score が `--break-at` を下回った |
| 129、130、143 | `SIGHUP`、`SIGINT`、`SIGTERM`(128 に信号番号を足した値)で止まり、途中の報告を書いた |
| 3 | 走行は終わったが、判定のない mutant が残った(`run.state` が `unjudged`) |

テストが予算の時間を超えた mutant は、すぐには検出に数えない。
予算は基準実行の所要時間から決めた固定の値(被覆するテストの合計か、テストを並列に走らせた基準実行の全体の、短い方の 2 倍に 2 秒と、猶予 5 秒)なので、基準より忙しい機でも超える。
超えた後、mutant のない同じテストを新規 process で走らせ、今の機での所要時間を測り直す。その所要時間から予算を作り直して mutant を新規 process でもう一度実行し、終われば再実行の判定を採り、二度目も超えたときだけ `Timeout` とする。
対照の実行が、最初の予算の 5 倍と 5 分の長い方までに終わらなければ、`Timeout` でなく `Pending` にして `unjudgedBy.contendedTimeout` へ数える。
Linux では、mutant のある状態でテストを走らせる process に常駐メモリの上限も課す。上限は、mutant のない全テストの実行で測った最大の 2 倍に 1 GiB を足した値で、process と動いている子 process のそれぞれの最大を足して数える。際限なくメモリを確保する mutant をこの上限で止める。
上限は 250 ms ごとに確かめるもので、メモリを予約しない。機の空きが上限より少なければ、kernel が先に process を止めることがある。
上限を超えた後は同じ手順で確かめ、二度目も超えたときだけ `Timeout` とし、超えた上限を `statusReason` に書く。
probe 回数の上限は時間によらないので、`Timeout` のままである。
Stryker.NET、StrykerJS、PIT は固定の期限のままで、忙しい機には人が大きくする定数で対処する。

## 変更による選別

`--since REF` では、`REF` から変わった全ファイルを、対象と対にしたテスト project の build graph に照らして分類する。
分類は、production のソース、テスト、参照する project、build の入力、削除、関係不明の file である。
compiler 入力に含まれない file も、外部 import や実行時の fixture として使われうるため、影響なしとは断定しない。
関係不明の変更と削除は、`bin` と `obj` の中でも対象全体へ広げる。

| 変わったもの | 選択 |
|---|---|
| 変更がない | `no-impact`：候補なし |
| production のソース、テスト、参照する project、build 入力、削除、関係不明の file | `full-production`：`--mutate` が許す対象の production の全ファイル |
| 同じ変更に `--changed-lines` | `changed-lines`：変わった production の変更行に重なる mutant だけの明示した部分集合 |

全範囲を選んだ理由と file は、`run.selection[].reasons` に残す。
変更行の部分集合が外すテスト、build 入力、参照先、削除、未変更の呼び出し元などの関係は、`run.selection[].unanalysed` と console 要約に残す。
`changed-lines` も判定の後に未分析の関係を出力する。
`--since` に `--changed-lines` を併せた走行と、`--mutate` を指定した走行は、build の前に production の project の `Compile` item を MSBuild の評価で読む。
評価は build しない。
`--changed-lines` では、`Compile` item にも project の置き場の下にも、消えずに残る変わった `.cs` が無い対象を、`no-changed-source` として build から外す。
`--mutate` では、どの `Compile` item も glob に入らない対象を、`outside-mutate-scope` として build から外す。
両方を指定したときは、両方の条件を満たす対象だけを残す。
外した対象は、変異を持たない対象として報告の `run.emptyTargets` と console 要約に残り、`run.selection` の項目は対象とテストの project の評価した `Compile` item から作る。
評価に失敗した対象は外さず、今と同じに build する。
全対象を外したときは何も build せず、変異の無い走行と同じに終わる。
選別は対象ごとに報告する。
関係不明の file は、文書に見えるものも含め、指定した全対象を広げる場合がある。
project 間の参照は、StructuredLogger が MSBuild の評価から作る `ProjectReference` graph を推移的に辿る。
assembly 名や出力 directory からは推測しない。
選別は、全体の再利用の指紋に含まれる。
分類が見ない範囲は [docs/limitations.md](docs/limitations.md) にある。

## 変更行の判定

`run --since REF --changed-lines` は、同じ `REF` から変わった行に報告範囲が重なる mutant だけを生成する。
`changed-lines` はその報告を判定し、変わった行に未検出の mutant があれば非ゼロで終了する。
変わった行は、作業木と `REF` の差分の新しい側の行、未追跡ファイルの全行、`REF` から移動か改名したファイルの全行である。
移動と改名は、削除と追加として扱う。
status が `Survived` か `NoCoverage` の mutant を未検出と数え、変わった行の外の mutant は結果に入れない。
変わった行の mutant が `Pending` なら未検出とは数えないが、合格とも言えないので、未検出がなければ `changed-lines` は 0 でなく 1 で終わる。
生成が 0 件でも、報告が `failed` または `interrupted` なら、未検出がなくても終了コード 1 である。
未知の state は読取失敗にし、`run` を持たない旧形式の報告は従来どおり判定する。
完了した実行で生成が 0 件なら成功するが、その判定は変わった行だけの結果である。
報告が未分析の関係(変えたテスト、build の入力、削除、未変更の呼び出し元)を記録していれば、`changed-lines` は正常な判定でも失敗の診断でもそれを出力する。
全量の実行で生成が 0 件なら全量の検証入口が失敗する。

push 前の検査の例を示す。
基点は push する範囲の始点で、ここでは upstream との分岐点である。

```bash
base=$(git merge-base HEAD '@{upstream}' 2>/dev/null || git merge-base HEAD origin/develop)
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project path/to/Target.csproj \
  --test-project path/to/Target.Tests.csproj \
  --since "$base" --changed-lines --output .mutation-output/push
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll changed-lines \
  --report .mutation-output/push/reports/mutation-report.json --since "$base"
```

| 終了コード | 意味 |
|---|---|
| 0 | 変わった行の mutant に未検出なし。変わった行に mutant が一件もない場合を含む |
| 1 | 報告か差分の読取失敗、または未検出がなくても変更行に `Pending` がある・走行が失敗した・中断した |
| 2 | 変わった行の mutant に未検出が一件以上。各件を `path:line:column status mutator: replacement` で出力 |

## 制約事項

- 実測済みの platform は Linux であり、Windows と macOS は実測していない。
- static の文脈にある変異と、テストの外か static 初期化の最中に実行される変異は、隔離が必要になる場合がある。
  通常の被覆テストがあれば共有の worker で先に実行し、生存した場合だけ新規 process で確かめる。
  `--exclude-static` を指定すると、これらの変異は Ignored として報告する。
- source の所在つきの制約は [docs/limitations.md](docs/limitations.md) にある。

## 開発とセキュリティ

開発の規則は [CONTRIBUTING.md](CONTRIBUTING.md)、リリースごとの変更は [CHANGELOG.md](CHANGELOG.md)（英語）にある。
保守者向けの文書の一覧は [docs/README.md](docs/README.md) にある。
脆弱性は公開の issue に書かず、[SECURITY.md](SECURITY.md#セキュリティポリシー) の方法で報告する。

### 脅威モデル

mutation-dotnet はサンドボックスではない。対象の project のビルドとテストを、`dotnet test` が一度行うのと同じ利用者の権限で、何度も実行する。
自分の秘密は持たない。
守るものは次である。

- 判定の正しさ。報告が検出、生存、未確定とする mutant の区別である。
- 利用者のソースと機械。ビルドとテストのプロセスから届くファイル、資格情報、ネットワークである。
- 公開したソース。`main` の各 `vX.Y.Z` タグが指すコミットである。

想定する攻撃者は、このリポジトリへプッシュできる者かタグを動かせる者、本体が依存する NuGet のパッケージを侵害した者、同じ機械の別の利用者、利用者が書いていない対象の project と報告のファイルである。

| 信頼の境界 | 越える経路 | 脅威 | 扱い |
|---|---|---|---|
| このリポジトリから利用者のチェックアウト | 利用者が `vX.Y.Z` タグをチェックアウトする | 動かしたタグか、所有者が作っていないコミット | 公開したタグは動かさず、侵害した版は直ちに取り下げる（[CONTRIBUTING](CONTRIBUTING.md#公開した版)）。それ以上が要る利用者はコミットで固定する |
| NuGet から本体 | 本体をビルドするときに restore が依存を解決する | 既知の脆弱性のある依存か、差し替えられた中身 | restore は `packages.lock.json` の内容のハッシュを照合し、`scan-dependencies` がリリースの前に lock file を OSV と照合し、GitHub Actions の毎週の workflow が読み取りだけの権限で最新のタグを照合する |
| 対象の project から利用者の機械 | 対象の MSBuild の target、source generator、analyzer、テストを、一部は変異させたコードで動かす | 害のあるコードを動かす project か、テストに別のファイルを消させたり上書きさせたりする変異 | 害のあるコードは受け入れる。その project のビルドとテストは、もともと利用者の権限で動くからである。信頼しない project は、コンテナか仮想マシンで走らせる。変異は path を守る検査を外しうるので、ファイルを消すテストと共有のサービスへ書くテストは、失ってよい環境でだけ走らせる |
| テストのプロセスから本体 | worker のプロセスが Unix domain socket でテストの結果を返す | 結果を読むか偽る、同じ機械の別の利用者 | socket とソースの写しは、所有者だけが開ける、名前が無作為なディレクトリの中に作る |
| 本体から起動する道具 | `/bin/sh` と、`DOTNET_HOST_PATH` と `PATH` で探した `dotnet`、`git`、`setsid` を起動する | `PATH` 上の差し替えたプログラム | 受け入れる。利用者の `PATH` を書き換えられる者は、`dotnet` 自体を差し替えられる |
| 報告から読み手 | `mutation html` が、報告のソースの断片とテスト名をページにする | ブラウザでスクリプトとして動く、報告の中のマークアップ | 全ての値を HTML として符号化し、ページの Content Security Policy がスクリプトと外部への要求を禁じる |
| 報告から共有した相手 | 報告はソースの断片、ファイルの path、テスト名を持ち、`--evidence` は要求と応答も持つ | ソースか手元の path の開示 | 環境変数と作業ディレクトリはハッシュでだけ記録する。共有する前に、報告の中身を読む |

次は範囲外とし、配布の仕方か下のシステムの性質が変わるときに見直す。

- 利用者のアカウント、SDK、compiler を既に握った攻撃者。どれも本体とテストを差し替えられるからである。
- テストと、ネットワーク、サービス、ビルドの出力の外のファイルとの隔離。どれがテストに要るものかを、本体からは見分けられないからである。
- 署名したタグと再現できるビルド。公開したバイナリでなく、ソースのチェックアウトで使うからである。

## アーキテクチャの標準

アーキテクチャの標準は [architecture-standard](https://github.com/YukiIto1999/architecture-standard) にある。
準拠の基準は、常に現在の標準本文である。
適用は、標準の README の「適用のしかた」に従う。
現在の契約と読者向け文書の入口は、この README にある。

### システムの性質

値は、標準の README の前提の語彙で書く。

- 利用者: 不特定多数
- 権限の差: なし
- UI: ターミナル / GUI
- ロケール: 一つ
- 配布: する
- アクセス元: 同じマシン
- 呼び出し元: 同じプロセスだけ
- 実行形態: 都度起動
- 永続データ: 作り直せる
- 正本の所在: システム外
- 保存義務: なし
- 個人情報: なし
- 法令や契約の要求: なし
- 外部の利用者: いる
- 可用性の合意: なし
- 同時更新: なし
- 寿命: 継続する
- AI モデル: なし
- 金額: 扱わない
- 在庫: 扱わない

mutation-dotnet は一回の走行ごとに起動するコマンドで、公開リポジトリのリリースタグで配る。
GUI は、`mutation html` が書くオフラインの HTML のページである。
扱う状態の正本は対象のソースである。報告と保存した判定は走り直せば作り直せ、一つの出力先は同時に一つの走行だけが使う。
常駐するサービスと分ける顧客を持たないので、計画停止とテナントの値を持たない。

### 標準からの逸脱

次の理由は coding agent が書いたもので、所有者は確認していない。

| 外した既定 | 代わりに採ったもの | 理由 | 見直しの契機 |
|---|---|---|---|
| [ArchUnitNET](https://github.com/TNG/ArchUnitNET) による依存方向の検査 | `verify` が走らせる自作の検査 `ArchitectureFacts` | compiler の意味モデルでソースを読むので、assembly に跡が残らない `nameof`、定数、`using` も見え、名前空間とディレクトリの対応も照合できる | ArchUnitNET がソースを読むようになるか、ArchUnitNET が報告する違反を自作の検査が見落としたとき |
| EffectSystem による副作用の記述 | `application/` の port と `infrastructure/` の実装。予期した失敗は `Result`、後始末は `using` | worker は .NET 8 以降の対象のランタイムで動く必要があり、EffectSystem は .NET 10 だけを対象にする。エンジンだけで採ると、同じプロセスの扱いに二つの書き方が残る | worker が動くランタイムを EffectSystem が対象にするか、再試行と補償がプロセスの扱いの外へ広がったとき |

## ライセンス

[MIT](LICENSE)
