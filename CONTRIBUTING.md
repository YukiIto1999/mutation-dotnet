# CONTRIBUTING

## 開発環境

devenv が .NET SDK と検証入口を管理する。
作業前にリポジトリの root で `devenv shell` を実行する。

## ブランチ

統合ブランチは `develop`、リリースブランチは `main` である。
変更は `develop` から枝を切り、作業後に `develop` へ戻す。
`main` への直接コミットはしない。

ブランチ名は commit の型と同じ prefix を付ける。

| prefix      | 用途                         |
| ----------- | ---------------------------- |
| `feat/`     | 機能追加                     |
| `fix/`      | バグ修正                     |
| `refactor/` | 挙動を変えない構造改善       |
| `docs/`     | ドキュメント                 |
| `test/`     | テスト                       |
| `style/`    | 挙動に影響しない表記の統一   |
| `chore/`    | 雑務・依存更新・リリース準備 |
| `ci/`       | CI 設定                      |

## コミット

コミットは `型: 要約` の一行で書き、型はブランチの prefix に揃える。
要約は変更の目的を日本語の体言止めで書き、本文は付けない。
要約の書き方は、README が示す architecture-standard の `principles/documentation/commit-purpose.md` と `principles/documentation/sentence-endings.md` に従う。
一つのコミットには一つの関心のみを含め、無関係な変更は分ける。
`Co-authored-by` などの自動生成痕跡は残さない(`commit-msg` フックが拒否する)。

## マージ

フックはマージコミットにも一行の `型: 要約` を求めるため、`develop` へは `--no-ff` でマージし、マージコミットは `chore: <作業名>の枝を統合` と書く。
作業ブランチはマージ後に削除する。

## 検証

検証は目的で入口を分け、リポジトリの root で実行する。
どの入口も、出力が 1800 秒途切れた走行を終わらない走行とみなして止める。
全体の時間の上限は置かない。固定の上限は、他の作業と重なって遅いだけの走行を落とす。
作業機に `heavy-run` があれば、どの入口も自分を別の資源の枠(systemd の scope)に置く。検証の枠には memory の上限があり、分析の枠は CPU を空きだけで使う。呼び手は枠を指定しなくてよい。

| 入口 | 目的 | 実行する時点 | 中身 |
| --- | --- | --- | --- |
| `devenv shell verify` | 作業中の確認 | 触れた性質を確かめるとき | 警告 0 の build(S3776 の認知的複雑度 15 を含む)と、`Category("Medium")` の無いユニットテスト |
| `devenv shell verify-push` | 受入 | 送る候補(`develop` への統合、リリース)に一度 | lock file どおりの restore、`scan-dependencies`、`verify` の中身、実際の SDK の build を使う `Medium` のユニットテスト、E2E 検証 |
| `devenv shell -- scan-dependencies` | 既知の脆弱性の照合 | 依存を変えたとき(`verify-push` が走らせる)とリリースの前 | `packages.lock.json` の依存と OSV の照合 |
| `devenv shell -- mutation-select [比較元] [engine の引数…]` | 分析 | 作業の終わり、統合の前 | HEAD の commit の、比較元から変わった `src/Mutation` の行に重なる mutant を判定し、未検出を一覧にする |

受入は `verify-push` が決め、送る候補に対して一度走らせ、同じ内容で繰り返さない。
hook は置いていないので、統合とリリースの前に作業者が走らせる。
`verify-push` は、送る候補として HEAD の commit を受け入れ、作業木の未 commit の変更は含めない。
候補を受入専用の clone(`$DEVENV_STATE/accept/mutation-dotnet`)へ取り出し、その中の devenv で候補自身の `verify-push-run` を走らせる。
分析の `mutation-select` も同じ形で、HEAD の commit を分析専用の clone(`$DEVENV_STATE/analysis/mutation-dotnet`)で走らせ、結果は起動した checkout の `.mutation-output/select/` に残す。
build は隣の `typemodeling-dotnet` を相対の path で参照するので、それぞれの clone と同じ親へ、`main`(最新の release)を取り直した専用の clone を置く。
隣の live checkout では、作業中の版が結果を左右し、別の作業の build や clean が走行の途中で参照先の assembly を消す。使った commit は走行の最初の行に出る。
作業中の `verify` は、共同開発の便のため隣の live checkout で build する。
走行中に作業木を変えても走行に混ざらないので、受入と分析の間も作業木で作業を続けられる。
専用の clone は走行をまたいで使い回して build の続きを使い、追跡外で無視されない file は走行の前に消す。
git が無視する build の出力は前の候補から持ち越すので、消した project の古い出力など持ち越しが疑わしいときは、`git -C .devenv/state/accept/mutation-dotnet clean -ffdx`(分析なら `analysis`)で専用の clone を空にしてから走らせる。
同じ用途の二つの走行が同じ clone を同時に使わないよう、repository の錠を用途ごとに取り、後から起動した走行は前の走行の終わりを待つ。
`verify-push-run` は開始と終了で、木が送る候補(HEAD)と同じであることを確かめ、未 commit の変更か未追跡の file があれば不成立にする。
コミットは、その単位が触れた性質の検査が通った内容で作り、コミットごとに `verify-push` を待たない。
E2E の suite は順に、変更によらず全て走らせる。
suite どうしが build の出力と fixture の作業場所を共有しないことを確かめていないので、並列にも、変更の影響での選択にもしない。
影響で選ばないので、選択の見逃しを照らす全量回帰は持たない。

依存の既知の脆弱性は、`packages.lock.json` を OSV と照合する `scan-dependencies` だけで判定し、NuGet の audit は使わない。
依存を変えたときは、`dotnet restore Mutation.slnx` が書き換えた `packages.lock.json` を同じコミットに含める。
受入は `--locked-mode` で restore するので、依存の宣言と食い違う lock file を受け入れない。
リリースした版に後から見つかった脆弱性は、毎週の workflow(`.github/workflows/osv-scheduled.yml`)が最新のリリースタグを照合して見つけ、修正した版のリリースで直す。

mutation は検出力の分析であり、commit、push、統合、release の合否を決めない。
分析は受入と取消、終了 status を共有しない別の走行で、受入と作業中の確認より低い優先度(`nice -n 19`)で走らせる。
`nice` は CPU の配分を下げるだけで memory の上限を置かないので、`heavy-run` の無い作業機では、CPU を空きだけで使い memory に上限のある実行枠(systemd の user slice など)の中で起動する。
結果は、作業の文脈が残っているうちに作業者が読む。未検出の mutant ごとに原因(検証の不足、元の実装の欠陥、等価な変異、契約が許す差)を確かめ、検証を足すか、実装を直すか、閉じる。

`mutation-select` の比較元の既定は `origin/develop` との分岐点で、統合していない作業の全体を調べる。
第一引数に commit を渡すと、その commit と HEAD の分岐点から調べる。
前回の分析からの差は比較元にしない。
間に合わなかった分析の範囲が次の回へ積み上がり、いつまでも終わらない範囲になる。
続く引数は engine の `run` へそのまま渡すので、範囲が大きければ `--mutate 'domain/**'` のように file で分けて走らせる。
判定は `run --since <比較元> --changed-lines --mode review` が行い、変わった行の未検出は `changed-lines` が `.mutation-output/select/undetected.txt` に出す。
変更行の外に残る影響(未変更の呼び出し元、変わったテスト、build の設定、参照先、削除した file)は調べず、engine が報告の `run.selection[].unanalysed` に関係と file を書く。
`src/Mutation` の外の production(`Mutation.Cli`、`Mutation.Worker`)は対象に入れていない。
途中で止まった走行は確定した判定を保存に残すので、同じ commit で同じ端末から起動し直すと続きから判定する。
違う commit の判定は継承しない。engine 自身の assembly が判定の同一性に入り、この分析では engine が対象そのものだからである。
終了 status は engine のもので、未検出があっても 0 にする。判定できない mutant が残れば 3、出力の途切れで止めれば 124 になる。

engine 全体を調べる入口は持たない。
engine の mutant は一万件を超え、一回の作業の中で終わらず、読む人のいない一覧だけが残る。

S3776 の既存違反は、`docs/conformance-baseline.json` の基線台帳に記録した member だけを、台帳の id を Justification に書いた `SuppressMessage` で抑止する。
台帳にない member へ抑止を加えない。

テストの置き場(`tests/`)の外にある判定器は、root の `.gitattributes` に `judge` 属性で宣言する。
宣言するのは、analyzer の規則と重大度(`.editorconfig`、`SonarLint.xml`)、禁止した API の名簿(`BannedSymbols.txt`)、基線台帳(`docs/conformance-baseline.json`)である。
`tests/e2e/medium/` の下の fixture(変異させる対象とそのテスト)は、E2E の script が判定する入力なので `-judge` で外す。
判定器と他の設定が同じ file にある `devenv.nix`(検証の入口)と `Directory.Build.props`(analyzer の据え付けと警告の扱い)は宣言しない。
これらの検証に関わる部分を変えたときは、差分を判定器の変更として挙げる。
変えた判定器は `judge-diff origin/develop`(`develop` への統合のとき。比較元は送る候補が含まれない統合先の commit)で挙げ、期待値の出所を添えて報告する。

変更を受け入れる CI は置いていない。
受入の実行者は作業者で、`verify-push` が受入を決める。
GitHub Actions で走るのは、リリースした版の脆弱性を調べる毎週の workflow だけで、変更を止めない。
commit の規約と secret の漏洩の検査は、作業機の global hook(commit-msg、pre-commit)が担う。

## 文書

追跡する文書は、README(英語)、README.ja(日本語)、CHANGELOG(英語)、CONTRIBUTING、LICENSE、`docs/` である。
README は英語を正本とし、README.ja は同じ変更で正本に合わせる控えとする。

`docs/` は、保守者向けに現在の source と test を投影した日本語の文書を置く。
入口は `docs/README.md` で、アーキテクチャ、制約、性能の測定手順、標準からの逸脱、標準への適合の基線台帳を持つ。
`docs/` の文書は、対応する source や test を変える変更と同じ変更で更新する。
読み手がいなくなった文書は、必要な情報を移してから取り除く。

計画、調査、実験、下書き、作業台帳は、追跡されない `work/` に置く。
`work/` は各 checkout に任意で存在する一時的な場所である。
追跡する文書は `work/` の内容に依存しない。
作業が終わったら、保守に必要な意味を移してから、不要になった作業記録を取り除く。

移す先は、現在の実現方法ならコード、保証する振る舞いならテスト、変更の理由なら commit の件名、採らなかった理由なら判断を所有するコードの近くの実装コメント、読者向けの説明なら `docs/` である。
独立した決定の記録の文書は作らない。

文書の日本語は、段落と箇条書きを句点で終わる完結した文で書き、一つの文を一行に置く。
commit の件名、実装コメント、ドキュメントコメントの日本語は、句点も読点も使わない体言止めで書く。
見出しと表のセルは、文の規律の対象にしない。

## リリース

1. `develop` で `CHANGELOG.md` に該当バージョンの節を追記する(セマンティックバージョニング)。
   package、`--version`、SARIF の tool の版は、build がこの節の見出しから取る。
2. `chore: X.Y.Z のリリースを準備` でコミットし `develop` へマージする。
3. マージした commit で `devenv shell verify-push` を一度走らせる。
4. `main` を該当コミットへ進め、`vX.Y.Z` タグを付ける。

registry への配布は行わない。
利用側は checkout したリポジトリのリリースタグを参照する。
