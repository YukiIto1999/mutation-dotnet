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
各入口は一走行の上限を `devenv.nix` の入口のコマンドに持つ。
上限は終わらない走行と資源の占有を止めるためだけの値で、時間の目標にしない。

| 入口 | 目的 | 上限 | 実行する時点 | 中身 |
| --- | --- | --- | --- | --- |
| `devenv shell verify` | 作業中の確認 | 690 秒 | 触れた性質を確かめるとき | 警告 0 の build(S3776 の認知的複雑度 15 を含む)と、`Category("Medium")` の無いユニットテスト |
| `devenv shell verify-push` | 受入 | 7200 秒 | 送る候補(`develop` への統合、リリース)に一度 | `verify` の中身、実際の SDK の build を使う `Medium` のユニットテスト、E2E 検証 |
| `devenv shell mutation-select` | 分析 | 1800 秒 | 作業の終わりに一度 | HEAD の commit に対する選択型の mutation の分析。比較元から変わった `src/Mutation` の行に重なる mutant を engine の `--since --changed-lines` で選び、`--with-baseline` で前回の判定を継承し、`changed-lines` で判定する。比較元、候補、生成対象、未分析の範囲と生の終了 status を `.mutation-output/select/` へ、分析ごとの記録を `.mutation-output/select/runs/` へ残し、未検出 mutant と失敗を `work/backlog.md` へ追記する |
| `devenv shell mutation-full '<問い>'` | 分析 | 18000 秒 | 全量で答える問いがあるときだけ明示して | HEAD の commit に対する全量の mutation の分析。問い、commit、生の終了 status を `.mutation-output/full/` へ残し、前回から増えた失敗と未検出 mutant を `work/backlog.md` へ追記する |

受入は `verify-push` が決め、送る候補に対して一度走らせ、同じ内容で繰り返さない。
hook は置いていないので、統合とリリースの前に作業者が走らせる。
`verify-push` は、送る候補として HEAD の commit を受け入れ、作業木の未 commit の変更は含めない。
候補を受入専用の worktree(`$DEVENV_STATE/accept/mutation-dotnet`)へ取り出し、その中の devenv で候補自身の `verify-push-run` を走らせる。
分析の `mutation-select` と `mutation-full` も同じ形で、HEAD の commit を分析専用の worktree(`$DEVENV_STATE/analysis/mutation-dotnet`)で走らせ、結果は起動した checkout の `.mutation-output/` と `work/backlog.md` に残す。
build は隣の `typemodeling-dotnet` を相対の path で参照するので、専用の worktree と同じ親へ、`main`(最新の release)を取り直した専用の clone を置く。
隣の live checkout では、作業中の版が結果を左右し、別の作業の build や clean が走行の途中で参照先の assembly を消す。使った commit は走行の最初の行に出る。
作業中の `verify` は、共同開発の便のため隣の live checkout で build する。
走行中に作業木を変えても走行に混ざらないので、受入と分析の間も作業木で作業を続けられる。
専用の worktree は走行をまたいで使い回して build の続きを使い、追跡外で無視されない file は走行の前に消す。
git が無視する build の出力は前の候補から持ち越すので、消した project の古い出力など持ち越しが疑わしいときは、`git -C .devenv/state/accept/mutation-dotnet clean -ffdx`(分析なら `analysis`)で専用の worktree を空にしてから走らせる。
同じ用途の二つの走行が同じ worktree を同時に使わないよう、repository の錠を用途ごとに取り、後から起動した走行は前の走行の終わりを待つ。
`verify-push-run` は開始と終了で、木が送る候補(HEAD)と同じであることを確かめ、未 commit の変更か未追跡の file があれば不成立にする。
コミットは、その単位が触れた性質の検査が通った内容で作り、コミットごとに `verify-push` を待たない。
E2E の suite は順に、変更によらず全て走らせる。
suite どうしが build の出力と fixture の作業場所を共有しないことを確かめていないので、並列にも、変更の影響での選択にもしない。
影響で選ばないので、選択の見逃しを照らす全量回帰は持たない。

mutation は検出力の分析であり、commit、push、統合、release の合否を決めない。
分析は受入と上限、取消、終了 status を共有しない別の走行で、受入と作業中の確認より低い優先度(`nice -n 19`)で走らせる。
`nice` は CPU の配分を下げるだけで memory の上限を置かないので、作業機では分析の入口を、CPU を空きだけで使い memory に上限のある実行枠(systemd の user slice など)の中で起動する。
上限で止まった走行は未完了として、timeout の生の終了 status(124 か 137)を残し、上限か中断で止めた走行の子孫は猶予の 30 秒の後に止める。
`mutation-full` は答える問いを一つの引数で取り、build と集計を含む全体に上限を掛ける。
全量は一回の上限に収まらないことがある。上限で止まった走行は確定した判定を残すので、同じ commit で同じ端末から起動し直すと続きから判定する。
続きでは対照を取り直し、残っていた判定の 1 割を実行し直して確かめる。環境変数も判定の同一性に入るので、起動のしかたを変えると継承しない。

`mutation-select` の比較元は、前回完了した分析(`mutation-full` か `mutation-select`)が `.mutation-output/select/analyzed-commit` に記録した commit である。
記録が無ければ upstream との merge-base(未 push の変更)、upstream も無ければ既定 branch まで遡らず、導入時点の HEAD を比較元にして同じ `analyzed-commit` へ記録する。
既定 branch まで遡ると、記録の無い初回に前回の分析からの変更ではなく分岐からの全変更を分析することになるため遡らない。
導入時点の HEAD より前の source は選択型の分析の対象外として、`selection.json` の `baseSource` と `outsideScope` に記録する。全量が要る問いには `mutation-full` を使う。
比較元と HEAD の差分のうち、内容が変わった `src/Mutation` の file の一覧は候補として記録するだけで、選択には使わない。
変更行の部分集合の外に残る影響は、engine が報告の `run.selection[].unanalysed` に書く関係と file を、そのまま `selection.json` の `unanalysed` に記録する。
未変更の呼び出し元、変わったテスト、build の設定、参照先、削除した file の影響がここに入る。
`src/Mutation` の外の production は engine に渡していないので、`outsideScope` に記録する。
影響の全体は `--since` だけの走行が選ぶが、変更が対象へ届けば対象の全範囲を候補にするので、答える問いは `mutation-full` と同じになる。そのため `mutation-select` は変更行の部分集合だけを扱う。
差分を取得できない場合は不成立(`diff-failed`)、変更が無い場合は変更なし(`no-change`)、候補はあるが変異できる箇所が無い場合は `no-mutant`、上限で止まった場合は未完了(`incomplete`)として区別する。
未検出 mutant は分析の結果で、終了 status を変えず、`selection.json` と `work/backlog.md` に残す。
生成対象は engine の `--since <比較元> --changed-lines` が選ぶ、変わった行に重なる mutant で、変わった file の一覧(`candidates`)は参考の記録として分けて残す。
変わった行の未検出は `changed-lines --report <報告> --since <比較元>` の判定で決め、その生の終了 status(未検出があれば 2)を残し、報告か差分を得られない 1 と上限切れは分析の不成立と未完了として区別する。
分析ごとに `.mutation-output/select/runs/<UTC 時刻>-<HEAD>/` を作って上書きせずに残し、比較元と HEAD を持つ `selection.json`、生の報告(`reports/`)、`changed-lines` の出力と終了 status、未検出 mutant ごとの記録 `undetected.json` を置く。
`undetected.json` は mutant ごとに、`changed-lines` が未検出として出したか(`onChangedLine`、受入に変更行の gate があれば止めていたか)と、後から書く原因(`cause`、architecture-standard の `principles/verification/test-reliability.md` が挙げる未検出の原因)、根拠(`causeEvidence`)、重大度(`severity`)の欄を持つ。
分析が完了すると HEAD を次回の比較元として記録し、不成立と未完了の場合は記録を進めない。
ただし導入時点の HEAD は、走行が完了しなくても次の走行が同じ commit から測るよう、走行の前に記録する。
選択の結果は全量の分析ではなく、`selection.json` の `scope` は `selected` である。

上限に達した走行は取り消され、合格として扱わない。
上限に達した走行は、所要が延びた原因(build の固定費、同じ内容の重複、資源の競合)を道具の出力で確かめて直し、上限の延長で済ませない。
S3776 の既存違反は、`docs/conformance-baseline.json` の基線台帳に記録した member だけを、台帳の id を Justification に書いた `SuppressMessage` で抑止する。
台帳にない member へ抑止を加えない。

テストの置き場(`tests/`)の外にある判定器は、root の `.gitattributes` に `judge` 属性で宣言する。
宣言するのは、analyzer の規則と重大度(`.editorconfig`、`SonarLint.xml`)、禁止した API の名簿(`BannedSymbols.txt`)、基線台帳(`docs/conformance-baseline.json`)である。
`tests/e2e/medium/` の下の fixture(変異させる対象とそのテスト)は、E2E の script が判定する入力なので `-judge` で外す。
判定器と他の設定が同じ file にある `devenv.nix`(検証の入口)と `Directory.Build.props`(analyzer の据え付けと警告の扱い)は宣言しない。
これらの検証に関わる部分を変えたときは、差分を判定器の変更として挙げる。
変えた判定器は `judge-diff origin/develop`(`develop` への統合のとき。比較元は送る候補が含まれない統合先の commit)で挙げ、期待値の出所を添えて報告する。

CI は置いていない。
受入の実行者は作業者で、`verify-push` が受入を決める。
commit の規約と secret の漏洩の検査は、作業機の global hook(commit-msg、pre-commit)が担う。

## 文書

追跡する文書は、README(英語)、README.ja(日本語)、CHANGELOG(英語)、CONTRIBUTING、LICENSE、`docs/` である。
README は英語を正本とし、README.ja は同じ変更で正本に合わせる控えとする。

`docs/` は、保守者向けに現在の source と test を投影した日本語の文書を置く。
入口は `docs/README.md` で、アーキテクチャ、制約、性能の測定手順、標準からの逸脱、標準への適合の基線台帳を持つ。
`docs/` の文書は、対応する source や test を変える変更と同じ変更で更新する。
読み手がいなくなった文書は、必要な情報を移してから取り除く。

計画、調査、実験、下書き、作業台帳は、追跡されない `work/` に置く。
`work/` は各 checkout に任意で存在する一時的な場所で、`mutation-select` と `mutation-full` が追記する `work/backlog.md` を含む。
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
