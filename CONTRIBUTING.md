# CONTRIBUTING

この文書の読み手は、このリポジトリを変更する開発者である。

## 開発環境

devenv が .NET SDK、CSharpier、osv-scanner と検証の入口を管理する。
作業前に、リポジトリの root で `devenv shell` を実行する。
direnv を使うなら、初回に `direnv allow` を実行すると、root へ移るだけで同じ環境になる。
ビルドは隣の `typemodeling-dotnet` のチェックアウトを参照するので、同じ親ディレクトリに置く。

## 構成

| path | 内容 |
| --- | --- |
| `src/Mutation/` | エンジン。`domain`（判定の規則）、`application`（走行の進行）、`infrastructure`（MSBuild、Roslyn、プロセス、報告）の三層 |
| `src/Mutation.Cli/` | コマンドの引数、出力、終了コード |
| `src/Mutation.Worker/` | テストを動かす子プロセス。対象のランタイムで動くので `net8.0` をターゲットにする |
| `src/Mutation.CompilerProbe/` | 対象のビルドが使った Roslyn を読み込み、編集をコンパイルする子プロセス |
| `tests/Mutation.Tests/` | ユニットテスト。実際の SDK のビルドを使うものは `Category("Medium")` を付ける |
| `tests/Mutation.ScriptedWorker/` | 決めた筋書きで応答する、テスト用の worker |
| `tests/Mutation.TestNames/` | テストメソッドの名前の CA1707 だけを抑止する suppressor。テストのプロジェクトが analyzer として読む |
| `tests/e2e/medium/` | フィクスチャのリポジトリへ CLI を走らせる検証 |
| `tests/performance/` | 実行時間の測定 |

層の責務と依存の向きは [docs/architecture.md](./docs/architecture.md) にある。

## 検証

検証の入口は [`devenv.nix`](./devenv.nix) に定義し、リポジトリの root で `devenv shell -- <入口>` として実行する。

| 入口 | 目的 | 実行する時点 | 中身 |
| --- | --- | --- | --- |
| `verify` | 作業中の確認 | 変更した内容を確かめるとき | 書式の照合、警告 0 のビルド、`Category("Medium")` の無いユニットテスト |
| `verify-push` | 受入 | `develop` へ統合する候補とリリースする候補に一度 | lock file どおりの restore、`scan-dependencies`、`verify` の中身、`Medium` のユニットテスト、E2E 検証 |
| `scan-dependencies` | 既知の脆弱性の照合 | 依存を変えたとき（`verify-push` が走らせる）とリリースの前 | `packages.lock.json` の依存と OSV の照合 |
| `mutation-select [比較元] [エンジンの引数…]` | 分析 | 作業の終わり、統合の前 | 比較元から変わった `src/Mutation` の行に重なる変異の判定と、未検出の一覧 |
| `coverage` | 分析 | テストを足す箇所を探すとき | ユニットテストが実行していない行と、一部の側だけ実行した分岐の一覧 |

どの入口も、出力が 1800 秒途切れた走行を、終わらない走行とみなして止める。
全体の時間の上限は、他の作業と重なって遅いだけの走行を落とすので置かない。
作業機に `heavy-run` があれば、どの入口も自分を呼び手と別の資源の枠（systemd の scope）に置く。

変更した C#、`csproj`、`props` のファイルは、`csharpier format <ファイル>` で整形する。
一つのファイルのコードは 200 行まで、一つのメソッドは 60 行まで、認知的複雑度は 15 までで、超えるとビルドが失敗する。
上限と analyzer の規則は `SonarLint.xml` と `.editorconfig` にある。

### 受入

受入は `verify-push` が決める。
統合とリリースの前に作業者が走らせ、同じ内容に対して繰り返さない。
一つの検査が落ちても残りを走らせ、落ちた検査と、使う成果物が無くて走らせなかった検査を最後にまとめて出す。
変更を受け入れる CI は置いていない。
GitHub Actions で走るのは、リリースした版の脆弱性を調べる毎週の workflow だけである。
コミットは、変更した内容の検査が通った状態で作り、コミットごとに `verify-push` を待たない。

`verify-push` は `HEAD` のコミットを、専用のクローン（`$DEVENV_STATE/accept/mutation-dotnet`）へ取り出して走らせる。
未コミットの変更は含めず、走行の間も作業木で作業を続けられる。
隣には `typemodeling-dotnet` の `main`（最新のリリース）のクローンを置く。
作業中のチェックアウトを隣にすると、そこでの変更とビルドが結果を左右するからである。
`mutation-select` も同じ形で、別のクローン（`$DEVENV_STATE/analysis/mutation-dotnet`）で走らせる。

クローンは走行をまたいで使い回し、Git が無視するビルドの出力を前の候補から持ち越す。
消したプロジェクトの古い出力など、持ち越しが疑わしいときは、`git -C .devenv/state/accept/mutation-dotnet clean -ffdx`（分析なら `analysis`）で空にしてから走らせる。

E2E 検証は、変更によらず全て順に走らせる。
ビルドの出力と作業場所を互いに共有しないことを確かめていないので、並列にも、変更の影響での選択にもしない。

### 依存

依存の既知の脆弱性は、lock file を OSV と照合する `scan-dependencies` だけで判定し、NuGet の audit は使わない。
依存を変えたときは、`dotnet restore Mutation.slnx` が書き換えた `packages.lock.json` を同じコミットに含める。
リリースした版に後から見つかった脆弱性は、毎週の workflow（`.github/workflows/osv-scheduled.yml`）が最新のリリースタグを照合して見つけ、修正した版のリリースで直す。
公開リポジトリの定時の workflow は、60 日間リポジトリに活動が無いと GitHub が止める。
止まったかどうかは `gh workflow list --all` で確かめ、`gh workflow enable osv-scheduled.yml` で再開する。

### 分析

変異とカバレッジの分析は、テストの弱い箇所を探す手掛かりであり、コミット、プッシュ、統合、リリースの合否を決めない。
結果は、作業の文脈が残っているうちに作業者が読む。
未検出の変異ごとに原因（検証の不足、元の実装の欠陥、等価な変異、契約が許す差）を確かめ、検証を足すか、実装を直すか、閉じる。

`mutation-select` の比較元の既定は `origin/develop` との分岐点で、統合していない作業の全体を調べる。
第一引数にコミットを渡すと、そのコミットと `HEAD` の分岐点から調べる。
前回の分析からの差は比較元にしない。
間に合わなかった分析の範囲が次の回へ積み上がり、いつまでも終わらない範囲になるからである。
続く引数はエンジンの `run` へそのまま渡すので、範囲が大きければ `--mutate 'domain/**'` のようにファイルで分けて走らせる。
未検出の一覧は `.mutation-output/select/undetected.txt` に出る。
変更行の外に残る影響（未変更の呼び出し元、変わったテスト、ビルドの設定、参照先、削除したファイル）は調べず、報告の `run.selection[].unanalysed` に関係とファイルを書く。
途中で止まった走行は、同じコミットで起動し直すと続きから判定する。
終了コードは、未検出があっても 0、判定できない変異が残れば 3、出力の途切れで止めれば 124 である。

`src/Mutation` の外の `Mutation.Cli`、`Mutation.Worker`、`Mutation.CompilerProbe` は `mutation-select` の対象に入れていない。
エンジン全体の変異を調べる入口も持たない。
変異は一万件を超え、一回の作業の中で終わらないからである。
全体の弱い箇所は、数分で終わる `coverage` の一覧で探す。
一覧は `.coverage-output/uncovered` に、一行に一件、ファイル、行、種類（`line` か `branch`）、到達を書く。

### 判定器の変更

テストの置き場（`tests/`）の外にある判定器は、root の `.gitattributes` に `judge` 属性で宣言する。
宣言するのは、analyzer の規則と重大度（`.editorconfig`、`SonarLint.xml`）と、禁止した API の名簿（`BannedSymbols.txt`）である。
`tests/e2e/medium/` の下のフィクスチャ（変異させる対象とそのテスト）は、E2E の script が判定する入力なので `-judge` で外す。
判定器と他の設定が同じファイルにある `devenv.nix` と `Directory.Build.props` は宣言せず、検証に関わる部分の差分を判定器の変更として挙げる。
変えたテストと判定器は、`develop` への統合のときに `judge-diff origin/develop` で挙げ、期待値の出所を添えて報告する。

## ブランチ

統合ブランチは `develop`、リリースブランチは `main` である。
変更は `develop` から枝を切り、作業後に `develop` へ戻す。
`main` へは直接コミットしない。

ブランチ名には、コミットの型と同じ prefix を付ける。

| prefix | 用途 |
| --- | --- |
| `feat/` | 機能追加 |
| `fix/` | バグ修正 |
| `refactor/` | 挙動を変えない構造改善 |
| `docs/` | ドキュメント |
| `test/` | テスト |
| `style/` | 挙動に影響しない表記の統一 |
| `chore/` | 雑務・依存更新・リリース準備 |
| `build/` | ビルドと検証の構成 |
| `ci/` | CI 設定 |

## コミット

コミットの件名は `型: 要約` の一行で書き、型はブランチの prefix に揃え、本文は付けない。
要約の書き方は、[README](./README.ja.md#アーキテクチャの標準) が宣言する architecture-standard の `means/git.md` の「コミットの件名には、変更の対象と、そこで成り立つ結果を書く」と `principles/documentation/sentence-endings.md` に従う。
一つのコミットには一つの関心だけを含め、無関係な変更は分ける。
`Co-authored-by` のような自動生成の痕跡は残さない。

## マージ

`develop` へは `--no-ff` でマージし、マージコミットの件名も一行で `chore: <作業名>の枝の統合` と書く。
作業ブランチは、マージした後に削除する。

## 文書

公開する文書は、README（英語）、README.ja（日本語）、CHANGELOG（英語）、CONTRIBUTING、SECURITY、LICENSE である。
README は英語版を正本とし、日本語版を同じ変更で正本に合わせる。
日本語の文書は、architecture-standard の `principles/documentation/sentence-endings.md` に従い、段落と箇条書きを句点で終わる完結した文で書き、一つの文を一行に置く。
継続する読み手のための文書は `docs/` に置いて Git で追跡し、計画、調査、実験、下書きは Git の追跡対象から除外した `work/` に置く。
設計判断の理由は、`work/` だけに残さず、コード、テスト、コミット、実装コメントから辿れるようにする。

`docs/` の文書は、現在のコードとテストを保守者向けに投影したもので、対応するコードかテストを変える変更と同じ変更で更新する。
どの文書を誰がいつ読むかは [docs/README.md](./docs/README.md) にある。
追跡する文書は `work/` の内容に依存しない。
採らなかった案の理由は、判断を所有するコードの近くの実装コメントに書く。

## リリース

1. `develop` から切った `chore/vX.Y.Z` の枝で、`CHANGELOG.md` の Unreleased の内容を、セマンティックバージョニングに従う該当バージョンの節へ移し、空の Unreleased の節を残す。
   パッケージ、`--version`、SARIF のツールの版は、ビルドがこの節の見出しから取る。
2. `chore: X.Y.Z のリリース準備` でコミットし、`develop` へマージする。
3. マージしたコミットで `devenv shell -- verify-push` を実行し、通ることを確かめる。
4. `main` をそのコミットへ fast-forward で進め、`git tag -a vX.Y.Z -m X.Y.Z` で注釈タグを付け、`main`、`develop`、タグをプッシュする。

パッケージレジストリへは配布せず、利用側はチェックアウトしたリポジトリのリリースタグを参照する。

### 公開した版

公開したタグは消さず、別のコミットへ付け直さない。
利用側はタグの名前で中身を固定しているので、直すときは新しい版を新しいタグで出す。

公開した版の取り下げは、タグをプッシュする所有者（YukiIto1999）が判断する。
所有者でない者が中身を作った版は、修正版を待たずに直ちに取り下げる。
重大な欠陥か脆弱性のある版は、修正版が出るまで使わせ続ける害のほうが大きいときに取り下げる。
それ以外の欠陥は取り下げず、次の版で直して CHANGELOG に書く。

取り下げるときは、タグを残したまま、README（英日）の導入の節に、取り下げた版、理由、代わりの版を書いて `main` へ出す。
脆弱性と侵害は、GitHub のセキュリティアドバイザリでも知らせる。
