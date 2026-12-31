# アーキテクチャ

この文書は、mutation-dotnet の engine を変更する保守者が、作業の前に現在の仕組みを確かめるための説明である。
正本は source と test であり、この文書は到達の入口と、source を一つずつ読んでも掴みにくい流れを示す。
source を変える変更と同じ変更で、対応する節を直し、対応する source が無くなった節は取り除く。
利用者向けの option と報告は README、検証入口は CONTRIBUTING、制約は [limitations.md](limitations.md)、測定の手順は [performance.md](performance.md) にある。
以下の path は、特記がなければ `src/Mutation/` からの相対である。
一つの型の検査は同じ名前で始まる複数の file に分かれていることがあり (`GraphHashFacts.cs` と `GraphHashLayoutFacts.cs` など)、ここにはその先頭の一つを挙げる。

## 実行の流れ

一回の `run` は、build、対象ごとの継承の照合、変異の生成、baseline、判定、報告の順に進む。
入口は `src/Mutation.Cli/commands/RunCommand.cs` の `Run` である。
対象とテストを位置で対にするか、一つの対象に複数のテストを指定する。
テストごとに判定し、同じコンパイルに対する同じ変異だけを集約する。
流れ全体の所有者は `application/usecases/run-mutation-testing/RunMutationTesting.cs` であり、対象一件の遂行は同じ directory の `TargetRun.cs` にある。

build の前に、変異を一件も作らないと決まる対象を外す。
`--since` に `--changed-lines` を併せた走行と `--mutate` を指定した走行だけが、`MutationSource` から `IProjectEvaluations`（`infrastructure/msbuild/ProjectEvaluations.cs`）で production の project の `Compile` item の絶対 path を `dotnet msbuild -getItem` の評価で読み、`domain/services/BuildScope.cs` の `Exclusion` が外す理由（`UnbuiltReason`）を決める。
`--changed-lines` は、消えていない変更 file のどれも project の `Compile` item でも置き場の下の `.cs` でもない対象を外す。
`--mutate` は、どの `Compile` item も変異の生成と同じ `MutationScope` に入らない対象を外す。
評価に失敗した対象は外さずに build する。
`--since` の差分は、どの走行でも build の前に一度解決し、解決できない対象は build せずに失敗にする。
build の間に編集された行も差分に入るよう、build した対象の差分は build の後に解き直す。
外した対象は、build も生成も検査もしない `PreparedTarget`（`Unbuilt` を持つ）になり、`TargetRun` が変異の無い `TargetResult` を作る。
保存した判定は読みも書きもしないので、次に build する走行の `--with-baseline` に前回の判定が残る。
外した対象の `run.selection` は、対象とテストの project の評価した `Compile` item だけの `TargetGraph` から `ChangeImpact` で作る。
`RunStateReport.cs` は外した対象を `run.emptyTargets` に理由とともに `built: false` で書き、console 要約は「build せず」と理由を出す。
残した対象だけを build の入口に渡し、全対象を外したときは build しない。
振る舞いは `tests/Mutation.Tests/mutating/BuildScopeFacts.cs`、`MutationSourceFacts.cs`、`tests/e2e/medium/solution/verify-solution.sh` が固定する。

build は `BinlogBuilds.BuildAsync` の一回だけで、TFM 指定があるときは選択した内側の build を実行する。
増分 build は、入力の更新時刻が成果物より古い compile を省き、省いた csc の引数を binlog に残さない。
そこで `$(NonExistentFile)` に存在しない path を与え、テストが依存する全 project の `CoreCompile` を必ず走らせる。
SDK の `CoreCompile` はこの property を出力に数えるので、常に古いと判定される。
restore、参照の解決、複写は増分のまま残る。
以前の build の引数を保存して照合する仕組みは持たず、csc の引数は常にその走行の記録から取る。
analyzer は利用者の build と同じに走らせる。
止めれば compile は数分の一の時間で済むが、元のソースが対象の analyzer を通ることを確かめる build が無くなり、analyzer を止めた build を失敗にする project も扱えない。
binlog は `BinlogEvents` が event の列として一度だけ読み、`RecordedBuild` が project の評価、project の実行、csc の command line を対応づける。
`BinlogCompilations.Read` はその一つの記録を各 suite で共有し、`TargetLocations` が project・構成・TFM を区別して対象の呼び出しを決める。
途中で切れた binlog や読めない binlog は走行全体の `BuildRecordUnreadable`、対象の compile が記録に無ければその対象の `CompilerArgumentsNotFound`、どの compile かを一つに決められなければ `CompilationUnresolved` の失敗にし、別の build で補わない。
build と worker の dotnet host の所在は `infrastructure/dotnet/DotnetHost.cs` が解決し、CLI の apphost 自体を再起動しない。

対象は順に処理し、対象の間は並列にしない。
対象一件の準備や検査が失敗しても、その対象を `TargetOutcome.Failed` として記録して残りの対象を続け、終了コードは 1 になる。
全対象の build が失敗した場合も、`RunMutationTesting.Record` が前回の報告を失敗した走行の報告で置き換え、元の型付き失敗を返す。
取り消しが要求済みなら、build の失敗より中断を優先する。
build そのものの失敗だけは全対象に及ぶ失敗として、実行全体を止める。
報告は全対象を通して一つ書き、終了コードの決定は `RunCommandExit.cs` の `ExitCodeAsync` にある。

走行は、始める前に出力先の `run.lock` を開いて占有し、終わるまで手放さない(`infrastructure/snapshot/OutputOwnership.cs`)。
使用中の出力先を指定した走行は `OutputUnavailable` で終える。
二つの走行が同じ出力先へ書くと、build の中間物と報告と判定の保存がどちらのものでもなくなる。

`--checkpoint` と `--resume` を指定した走行だけが `IRunCheckpoint` を開く。
`RunMutationTesting` は build 後の対象順の入力指紋を確認してから実行に進み、中断せず報告を書き終えた走行を再開不可にする。
`infrastructure/snapshot/RunCheckpoint.cs` はこの状態を token ごとに保持し、試行の directory を分けて中断時の判定記録を上書きしない。
入力照合は過去の判定を再利用する根拠にせず、再開した `strict` の基準実行と判定は通常の `strict` と同じ経路で行う。

## 変異の生成

対象のコンパイルは csc の引数から Roslyn で再構築し、対象が使う source generator も再実行して生成コードを含める。
所在は `infrastructure/roslyn/TargetCompilationLoader.cs` と `GeneratorExecution.cs` で、振る舞いは `tests/Mutation.Tests/mutating/GeneratorExecutionFacts.cs` が固定する。

候補は構文木を走査して集め、各演算子の構文条件と semantic model による検査で選別する。
`CandidateCollector.cs` が走査し、`MutationContexts.cs` の禁則と各演算子の条件が採否を決め、`MutationNumbering.cs` が文書順に連番を振る。
組み込み演算子の型が保たれる場合は再束縛を省く。
定数、ユーザー定義演算子、パターンなどは `InPlaceBinding.cs` が元の位置で置換した member を検査する。
単体置換は成立しても三項式によって別のオーバーロードに束縛され得る候補は、ソース経路へ渡す。
どこを変異させるかは、ファイルの glob、演算子名、呼び出し名、変更行の選別を `domain/aggregates/policy/MutationPolicy.cs` が一手に決める。
振る舞いは `tests/Mutation.Tests/mutating/SemanticFilterFacts.cs` と `MutationPolicyFacts.cs` が固定する。

`--since` の実行では、変異させるファイルの集合を、変わったファイルが対象の入力へ届く関係から選ぶ。
`GenerateMutants.Assess` が `domain/services/ChangeImpact.cs` を呼び、その結果の集合を `MutationPolicy` へ渡す。
関係の判定に使う入力は、`infrastructure/msbuild/TargetGraphs.cs` が MSBuild の評価と compiler 呼出しから作る。
project 参照は binlog に記録された評価の `ProjectReference` item から読み、対象とテストから推移的に辿った project の compiler 入力を集める。
assembly 名や出力 directory では参照関係を推測しない。
csc の記録を持たない参照先（C# でない project など）は、入力の不明な project として残し、その directory の下の変更を影響なしにしない。
変更は、production、テスト、参照先、build 入力、削除、関係不明に分類する。
compiler 入力に現れないことだけでは影響なしにせず、関係不明なら全範囲へ広げる。
`bin` と `obj` という directory 名を、入力ではない根拠にしない。
届く関係が一つもなければ `no-impact` で候補は空である。
届く関係があれば、変えたソースの未変更の呼び出し元と、変えたテストが検出する production を file より細かく選べないので、対象の全範囲(`full-production`)を候補にし、呼び出し元を `callers-of-changed-production` として理由に加える。
`--changed-lines` は広げず、変えたソースだけを候補にする明示した部分集合(`changed-lines`)にし、ほかの関係を `unanalysed` として残す。
消えたファイルと、行の差分を持たない binary のファイルは、`infrastructure/git/ChangedLinesFromGit.cs` が `git diff --name-only` から拾い、`ChangedLines.Deleted` に載せる。
選択は `CandidateSelection` として `PreparedTarget`、`TargetResult` を通り、`RunStateReport.cs` が報告の `run.selection` に書く。
選択を見分ける鍵(`ImpactAssessment.Key`)は、全体の再構築の指紋に含める。
振る舞いは `tests/Mutation.Tests/mutating/ChangeImpactFacts.cs`、`tests/Mutation.Tests/root/ChangedLinesRunFacts.cs` と `ChangedLinesDeletionFacts.cs`、`tests/e2e/medium/impact/verify-impact.sh` が固定する。

既定の演算子とその順序の正本は `CandidateCollector.DefaultOperators` であり、各演算子は `IMutationOperator` を実装する。
`--ignore-operators` は `IMutationOperator.Name`、既定では型名と突き合わせる。
演算子の実装は `infrastructure/roslyn/operators/` にある。

| 演算子 | 変異の内容 |
|---|---|
| `BinaryOperatorMutator` | 二項演算子を同系統の別演算子へ置き換える |
| `RelationalPatternMutator` | 関係 pattern の演算子を、境界の扱いだけが違う演算子と向きが逆の演算子へ置き換える。成立は compiler の束縛で決め、腕や case が到達不能になる置換と、網羅的だった `switch` 式の網羅性を失わせる置換は生成しない。境界の値を先の腕か隣の条件が除いている場合は、境界の置換も生成しない |
| `BinaryPatternMutator` | pattern の `and` と `or` を入れ替える。束縛が成立しない置換と、網羅的だった `switch` 式の網羅性を失わせる置換は生成しない |
| `IsPatternNegationMutator` | `is` 式の根の pattern を `not` で包み、根が `not` なら外す。型名とも読める定数名を右辺に取る `is` は式全体を否定する。変数を宣言する pattern を含む式も、確定代入が保たれる限り対象とする |
| `AssignmentMutator` | 複合代入演算子を同系統の別演算子へ置き換える |
| `UnaryMutator` | 単項演算子を除去し、増減演算子を反転する |
| `CheckedMutator` | `checked(...)` 式を外し、桁あふれの検査を外側の文脈へ戻す。外側も checked の場合と、実行時に桁あふれを検査する演算を含まない場合は対象外 |
| `LiteralMutator` | 真偽値と文字列のリテラルを裏返す。`System.Threading.Tasks` の `ConfigureAwait` に渡す真偽値は、違いが `SynchronizationContext` か既定でない `TaskScheduler` の下でだけ現れ、テストの結果に出ないので対象外 |
| `RegexMutator` | `Regex` の構築子と static method の pattern 引数に直接書いた文字列リテラルを、アンカーの除去、量指定子の除去・遅延化・回数の増減、文字クラスの否定の反転・要素の除去・範囲の端の増減、文字種の略記の否定、括弧の非捕捉化、先読み・後読みの肯否の反転などで書き換える。`Regex` を構築できない書き換えは生成しない |
| `ConditionMutator` | 分岐と繰り返しの条件式を定数または否定へ置き換える |
| `LinqMethodMutator`、`StringMethodMutator`、`MathMethodMutator` | 署名が対称な method の対を入れ替える。仕様は `MethodPairSwaps.cs` の一機構が持つ |
| `StringEmptyMutator` | `System.String.Empty` を `LiteralMutator` と同じ `"MUTATED"` に、`string.IsNullOrEmpty(x)` を `(x != null)` と `(x != "")` に、`string.IsNullOrWhiteSpace(x)` をそれらと `(x.Trim() != "")` に置き換える。同名の独自型の member、`nameof`、定数や `string` 以外の型の引数、束縛が成立しない置換は対象外 |
| `InitializerMutator` | 一次元配列の宣言・生成時の初期化子とコレクションを空にする。オブジェクト初期化子はコンストラクター引数を残して外す。必須メンバーや確定代入の条件を破る候補は生成しない |
| `NullCoalesceMutator` | 片側を残す。両辺が同じ型で右辺が null になり得る場合は優先順位も逆転し、両方に値があるときの選択を検査する。同じ識別子や同じ表記の呼び出しを入れ替えただけの変異は生成しない |
| `StatementRemover` | 呼び出し・代入・増減のほか、ループの `break`、`continue`、値のない `return`、`throw` 文、後続の動作が変わる `yield` 文を取り除く。`switch` の出口、構造上そのままジャンプ先へ抜ける末尾の `continue`・`return`・`yield break`、同じ脱出が直後に続くジャンプ、必要な戻り値や確定代入を失う編集は対象外 |
| `BlockBodyRemover` | `for`・`foreach` の本体と `catch` 節の本体のうち、実行する文が二つ以上のものを `{}` にする。ループの見出しと `catch` の型・フィルターは残す。`while`・`do` の本体、条件か更新式のない `for` や条件が一定の真の `for` の本体、未到達の本体、`yield` やディレクティブを含む本体、戻り値・確定代入を失う編集は対象外 |
| `MethodBodyNullifier` | member 本体の先頭で早期に脱出させる。戻り値は `default`、null を返せないと宣言した文字列では `""`、collection 式を書ける collection では `[]`。もともと同じ値を返すだけの本体は対象外 |
| `CopyOmissionMutator`（明示指定） | オブジェクト初期化子で同じ変数から異なるメンバーを同名のまま直接転記している場合に、転記一件を省く。必須メンバー、変換を伴う転記、自動実装でないアクセサーを通る転記は対象外 |
| `KeySelectorMutator`（明示指定） | `Enumerable.ToLookup`、`ToDictionary`、`GroupBy`、`OrderBy`、`ThenBy` と両降順版の `keySelector` で、`KeyValuePair` の `p.Value.Member` を `p.Key` に替える。nullable 注釈まで同じ型で、変換を伴わない場合に限る。要素選択、独自メソッド、`IQueryable` は対象外 |
| `CancellationForwardingMutator`（明示指定） | メソッドや delegate の呼び出しで、`CancellationToken` 型の値引数を同じ型の値引数へ直接渡す位置だけを `global::System.Threading.CancellationToken.None` に替える。取消通知の転送漏れを検査し、参照渡しや getter 呼び出し、同名の独自型は変えない |
| `BranchBodyRemover`（明示指定） | `if` または `else` の複数文を持つ枝を `{}` にする。条件の呼び出しや反対側の枝は変えない。単独文の削除、未到達の枝、`yield` やディレクティブを含む枝、戻り値・確定代入を失う編集は対象外 |

演算子ごとの振る舞いは `tests/Mutation.Tests/mutating/` の `BinaryOperatorMutatorFacts.cs`、`RelationalPatternMutatorFacts.cs`、`ExpandedOperatorFacts.cs`、`MethodBodyNullifierFacts.cs` などが固定する。

条件を定数にする、本体の先頭で脱出する、文か block を取り除く、という編集をそのままソースに当てると、到達しないコードや空の block が残る。
警告を Error にするプロジェクトでは、変異の中身と関係なくその警告で build が落ち、変異を実行できない。
そこで候補は、同じ振る舞いを、残骸を残さずに書く別の編集を持てる (`MutationCandidate.Rephrase`、`operators/Rephrasings.cs`)。
たとえば `if` の条件を `true` にする変異なら、条件を満たす枝だけを残し、それで到達しなくなる後続の文も取り除く。
範囲にディレクティブがある場合と、取り除く文にラベルがある場合は作らない。
単体編集の検査 (`SourceAdmission.RouteAsync`) が演算子の編集を拒否したときだけ別の編集を検査し、拒否されなければそれを変異の単体編集と再現の鍵にする (`MutationNumberingRouting.cs`)。
どちらも拒否されたら別の編集で単体のソースの経路へ回し、残骸の警告でなく変異の中身への拒否の診断を `statusReason` に残す。
切替 DLL への織り込み方は編集の書き方によらない。
`reference` は両方の編集を候補として並べる。
`tests/Mutation.Tests/mutating/RephrasingFacts.cs` が二つの編集の振る舞いの一致を、`RephrasedAdmissionFacts.cs` が振り分けを固定する。

`SchemataRewriter.cs` が対象の各 syntax tree へ変異を織り込み、一括 emit した assembly で実行時に一つずつ活性化する。
式は `MutationInjected.MutantSwitch.IsActive(id)` を条件にした三項演算子の連鎖へ、文は同じ条件の `if` と `else` へ、member 本体は先頭に挿入した `if (IsActive(id))` の早期脱出へ織り込む。
式内で真偽を反転して宣言の束縛範囲を保つ必要がある条件は、`(元の式) ^ IsActive(id)` の形にする。
三項演算子を置けない文脈は `StatementContexts.cs` が正規化する。
compiler が引数の書かれた文字列を `CallerArgumentExpression` の引数へ渡す呼び出しでは、その引数の中の変異を織り込まず、単体のソースの経路へ回す(`CapturedArguments.cs`)。
織り込めば、変異を有効にしない実行でも渡る文字列が変わり、例外の文面などが元のプログラムと食い違うためである。
`tests/Mutation.Tests/mutating/SchemataRoundtripFacts.cs` と `StatementContextFacts.cs` が織り込みの結果を固定する。

注入する `MutantSwitch` の source は `MutantSwitchSource.cs` の `Template` が正本である。
このクラスは、活性化する変異の連番、probe 呼び出し回数の上限、被覆収集の状態、probe ごとの hit の記録を持つ。
観測口の無い被覆の観測では、probe の通過回数を thread ごとに別の cache line の欄へ数え、取り出すときに合計する。
並行するテストが一つの欄を奪い合わないためである。
worker がテスト文脈ごとに到達を帰属させるときは、`MutantCount` が返す変異の総数の大きさの bit の表へ、lock を取らずに記録する (`src/Mutation.Worker/observation/ContextHits.cs`)。
テスト別の帰属を使う経路では、`StaticContextRewriter.cs` が static constructor の本体を `EnterStatic` と `ExitStatic` で包み、static 初期化子の値を `CloseStatic<T>(OpenStatic(), 値)` の第二引数として評価する。
そこから呼ばれた probe も static hit として記録する。
値を delegate に移さないので、初期化中の `MethodBase.GetCurrentMethod()` は元の `.cctor` を返す。
包む対象は、変異させない文書や生成コードも含めた全ての文書から宣言の構文だけで選び、型の引数にも宣言に書かれた型をそのまま使う。
包めない形を黙って外す分岐は無い。
漏れた初期化から変異へ届いた実行は、最初に型へ触れたテストだけの到達として記録され、残りのテストを走らせないまま生存と判定させるためである。
`StaticContextTrackingFacts.cs` が宣言の形ごとに検査する。
ビルドで MTP 実行体と特定した `strict --detection-matrix` では、全件対照が消費するのは走行全体の到達集合だけである。
初期化子を計装せず、通過回数も加算しない。
初期化中に実行した probe は通常の到達集合に残る。
`--exclude-static` は従来どおり候補の構文上の位置で決まり、未到達の分類には活性化した新規 process の観測も必要である。
証明付き共有実行を使う MTP の `strict` は、ほかの runner と同じく初期化を計装する。
単体ソースの候補列挙にも実行時の初期化計装は不要である。
注入クラスを変えるときは、worker の `src/Mutation.Worker/switching/SwitchAccessor.cs` の反射による束縛を揃える。

emit に失敗したときは、`SchemataCompiler.cs` が rollback する。
`RollbackAnalysis.cs` が compile error の位置から注入の目印 `mutation.id` を最内側へ遡って特定し、該当する変異を無効化して再 emit する。
前の error に隠れていた error は次の試行に現れるので、error を帰した変異が増える限り繰り返す。
増えなくなったときは、書換後の source を `mutated/<対象名>/failed-sources/` に残し、織り込むはずだった変異も全て単体の source で判定する。
変異が一件も無ければ対象の失敗とする。
`run` からの単体再検査では、既に選んだ文書と演算子に限って鍵を再計算する。
他のプロジェクトやソースはビルドから外さない。
直接指定する `reference --list` では従来どおり対象の候補を列挙する。
巻き戻した候補は、それだけでは `CompileError` にしない。
`SourceFallback` が `ReferenceKey` の示す一か所の編集を別の作業木に適用し、利用側も含めた build と元のテスト・変異後のテストを比較する。
単体のコンパイルエラーと、作業木の準備や runner の失敗による `Pending` は別に記録する。
`run` では、同一対象の単体候補群で元ソースの複写、元版ビルド、全テストの結果を共有する。
`strict` もこれは同じで、元版の対照は一括コンパイルした変異と同じく対象ごとに一度である。
変異側は元版の build を済ませた作業領域の文書に編集を当てて増分 build し、文書を原本の内容に書き戻してから全テストを新規プロセスで実行する。
書き戻しは更新時刻を進めるので、次の変異の増分 build は戻した文書も compile し直す。
書き戻せなければ作業領域を原本から写し直す。
元版実行後に変わる外部入力までは固定できない。
個別の `reference` は元版の実行を共有せず、変異ごとに作業領域を作り直す。
作業領域を作る前に、compiler の検査器が候補を調べる (`SourceFallbackProbe.cs`、`infrastructure/reference/CompilerProbes.cs`、`src/Mutation.CompilerProbe/`)。
対象を特定した build の binlog から対象の Csc の呼出しを一つに特定し、その csc の dll と同じ directory の Roslyn を別の process (`compiler/` に同梱) に読み込む。
その Roslyn が検査器より新しいメジャーの runtime 向けなら、csc の `runtimeconfig.json` で検査器を起動する (`infrastructure/dotnet/RuntimeConfigs.cs`)。
検査器は記録された引数から compilation を組み立て、利用者の作業木の文書に編集を当てて source generator をかけ直し、csc と同じ analyzer、抑止器、診断の重さ (analyzer config、`NoWarn`、`WarningsAsErrors`、`TreatWarningsAsErrors`) で build を失敗させる診断を探す。
analyzer の読み込みと診断の探し方は、候補の振り分けと同じ `TargetAnalyzers.cs` と `SourceAdmission*.cs` を検査器の project にも compile して使う。
generator の出力が変わらない編集は編集の及ぶ範囲 (`AdmissionReach`、`EditScope`) を、変わる編集は compilation 全体を調べる。
拒否を確定するのは、検査器の元の compilation が build を失敗させる診断を出さず、編集後に抑止されない Error が現れる場合である。
analyzer の読み込みに失敗した場合、analyzer が例外を出した場合も確定しない。
文書の byte 列の SHA-256 が候補を作ったときと異なる場合、対象の csc のほかの task か target が文書の file 名に触れた場合 (`infrastructure/reference/CompilerSites.cs`)、検査器が起動できない場合は確定しない。
確定した候補は `reference/probe.json` を証拠に `CompileError` とし、報告の `proof` は `probe` になる。
拒否を確定できなかった候補だけが元版の build と全テストの共有に進む。
検査器が判定できなかった候補は、その理由を報告の `statusReason` に `Compiler probe unavailable` として残す。
検査器は受け入れた編集で変わる全ての assembly と pdb を書き出す (`CompiledAssembly`)。
候補は、作業領域も build も作らずに、配備済みのテスト出力のその assembly を差し替えて判定する (`SourceFallbackSwap.cs`)。
変わるのは対象だけとは限らない。
既定の引数、公開の const、public な signature の編集は、対象の参照用の形 (参照 assembly の bytes) を変え、それを参照する利用側の出力も変え得る。
そこで検査器は、同じ build の binlog に記録された csc のうち、変わった参照用の形を参照するか、編集した文書を source に持つものを、起動の順に同じ Roslyn で作り直す (`ProbeBuild.cs`)。
参照用の形がまた変われば、その利用側へ続ける。
変わらなければそこで止まる。
build の増分判定と同じく、参照用の形が変わらない編集で作り直すのは対象だけである。
参照 assembly でなく実装の assembly を参照する利用側は、非公開の member も読めるので、それを含む metadata が変われば作り直す (`ProbeEmission.cs`)。
対象が参照する csc も編集した文書を source に持てば、対象より先にそれを作り直し、変わった参照の下で対象を判定する。
作り直すのは、テストの実行に届く csc と、テストの project が `ProjectReference` で届くのに出力を一つもテスト出力に配備しない project の csc である。
後者 (生成物の検証だけをする project など) が編集を拒むとき、同じ project のどの compile がテストの build に要るかは記録から決まらないので、増分 build に確かめさせる。
どの参照と配備がどの csc の出力かは、file の内容が一致することで決める (`ProbeOutputs.cs`、`ProbeDeployment.cs`)。
build が写す先の path と名前には頼らない。
テストの実行に届くのは、テスト出力に配備した assembly の csc と、その入力を書いた csc を逆に辿った組で、別の target framework の compile やほかのテストの project は含まない。
届く利用側の csc が編集を拒めば、通常の build も失敗するので `CompileError` とする。
変わる assembly を一つでも書けなければ、差し替えずに理由を添えて増分 build に回す。
csc の記録が無い利用側 (F# など、`ProbeSetups.cs`)、対象と異なる csc を使う利用側、変わる assembly を resource など参照でない入力として読む csc、編集した文書を `AdditionalFiles` など source でない入力としても読む csc、記録された csc のどの出力とも一致しない参照と配備、csc の記録が無いのに変わる assembly を metadata で参照する配備済みの assembly がこれに当たる。
差し替えるのは、元の全テストが worker の元版対照で成功し、配備済みのテスト出力の対象 assembly が binlog の対象の csc の出力と同じ bytes で (対象の準備が確かめ、違えば対象ごと中断する)、binlog で csc の後に、書き直す assembly の project の task が obj の assembly を受け取らない場合に限る。
task の判定は `infrastructure/reference/AssemblyRewrites.cs` が行い、写す・hash を取るなど内容を書き換えない SDK の task だけを除く。
検査器が書く assembly を信じられるのは、検査器が編集前の compilation を記録された引数で出力したものが obj の assembly と参照 assembly に byte 単位で一致する場合に限る (`ProbeEmitter.cs`)。
一致させるため、csc と同じく generator の生成した source の path の基点を `/generatedfilesout` の directory (無ければ出力の directory) にし、`/embed` の file と埋め込む source の `#line` の指す file に続けて、generator の生成した source をすべて pdb に埋め込む。
generator の生成した text の checksum の算法も csc と同じく `/checksumalgorithm` で上書きする。
build を失敗させる診断は抑止器を含めて検査が判定済みなので、出力のときは警告を Error に上げる設定を外す。
Roslyn の出力は抑止器を走らせず、抑止器が抑止する警告を Error に上げる対象 (`WarningsAsErrors` と抑止器の組) を出力できないからである。
一致しない対象の候補は差し替えず、増分 build に回す。
織り込んだ変異の実行を始める前の一行 (`RunProgress.ExecutionPlanned`) は、その後に単体の source で判定する候補の件数も出す。
織り込んだ変異を判定し終えた時点を、対象の判定の終わりと取り違えさせないためである。
候補の振り分けが決まり差し替えでの判定が終わると、対象ごとに一行、単体の source の候補の件数と、検査器の拒否、差し替え、増分 build の件数を進行の表示に出す。
増分 build に回した候補があれば、差し替えなかった理由ごとに件数を一行ずつ続ける (`RunProgress.SourceRouted`、`SourceFallbackRoute.cs`)。
検査器、差し替え、増分 build の各段は、終えた候補の件数を進行の表示に出す (`RunProgress.SourceProbed`、`SourceSwapped`、`SourceRebuilt`)。
確定した変異の件数 (`VerdictProgress`)、順をたどった割合 (`WalkAdvanced`) と同じ間引き (`ProgressCadence.cs`) を使い、総数の 20 分の 1 進んだとき、前の表示から 1 分経って進みがあるとき、総数に達したときに出す。
割合だけで間引くと、数時間の走行で数十分の間何も出ず、進んでいる走行と止まった走行を見分けられない。
差し替えはテスト出力を lane ごとに一度だけ写し、変異ごとに変わる assembly と、build が隣に pdb を配備した場所ではその pdb を書き、元の対照と同じ形の新規 worker で、変異の下で発見した全テストを一括実行してから元の bytes に戻す (`BaselineSuite.cs`)。
戻すときは、テストが足した file と directory と link を消し、消した、書き換えた、種類か権限を変えたものを写し直す。
長さを保って書き換え、更新時刻を戻したテストも見逃さないように、状態が同じ file は内容も比べる。
link は辿らないので、写しの外は触らない (`SwapLane.cs`)。
lane の数は `--strict-concurrency` で、テストの実行だけが lane の数で並ぶ。
写しは配備済みのテスト出力の隣に、その名前に `.mutation-<識別子>-<番号>` を付けて置く (`SwapLanes.cs`)。
出力の場所から上へ辿って fixture や repository の根を探すテストが、変異と関係なく失敗しないように、祖先と深さを配備と揃えるためである。
末端の名前だけは変わるので、差し替える前に、変異の実行と同じだけ並べて、全ての写しで元の内容のまま全テストを走らせる。
固定の port のように同時の実行と取り合うテストも、ここで見つかる。
どれかの写しで一つでも成功しなければ、候補をすべて理由を添えて増分 build に回す。
写しの名前は、写しを作る前に隣の `.lock` の file へ書き、使う間はその file を占有する。
写しは対象の差し替えが終わると消し、`.lock` は写しを消せたときだけ消す。
強制終了した走行と消せなかった走行の写しは、次の走行が `.lock` を占有できたときに、そこに書かれた名前のものだけを消す。
期限を超えた変異は、同じ lane で元の bytes の対照の所要時間を測り、それから作り直した予算で変異をもう一度実行して、また超えれば `Timeout` とする。
対照が終わらなければ競合による遅れとして未判定にする。
判定の根拠は `reference/result.json` (schema `mutation-assembly-swap/2`) に、差し替えた assembly の名前、SHA-256、差し替えた配備先とともに残す。
差し替えられなかった候補の増分 build は対象ごとに一つの作業領域で直列に行う。
参照用の形が変わらない編集では利用側の csc が省かれるので、テストの起動は元の build の特定を使う。
テストの実行が作業領域に足した file と directory は実行の後に消し、既存の file を書き換えたか消していれば作業領域を原本から写し直して、次の変異のテストに前の実行の状態を渡さない (`ReferenceWorkspacesSettle.cs`)。
build は SDK の build server と compiler server を使い記憶域を多く取るので、同時に一つだけにして強制終了を避ける。
切替 DLL を使わない MTP の対象では、worker は元のテストの UID を発見して終了する。
配備済みのテスト実行体を新規プロセスで一度起動し、発見した全 UID が一度ずつ成功を報告した場合だけ、その結果を元の名簿にする。
各単体検査の元版も、同じ UID と表示名を返す必要がある。
照合は `TargetRunDeployed.cs` と `ReplayReferenceTests.cs` が行う。
MTP のテスト実行体の native 実行 (配備済みの対照、単体検査の元と変異のテスト、`reference`) は、`infrastructure/reference/PlatformTestRuns.cs` が実行体を server mode の子プロセスで起動し、`testing/runTests` で UID を選んで、テストごとの最終状態を受ける。
結果の識別子は UID そのもので、TRX 拡張の有無と版に依らない。
server とのやり取りは worker と同じ `infrastructure/platform/` の client を使う。
server mode の実行体は合否によらず終了コード 0 で終わるので、失敗は各テストの状態から、異常は接続・要求の失敗、0 以外の終了コード、`timed-out` などの状態から決める。
VSTest は `dotnet test --no-build` の TRX logger で受ける。
配備済みの実行が失敗・異常終了・成功ゼロなら `PipelineFailure.NativeBaselineFailed` で対象を失敗とし、単体ビルドを一件も始めない。
切替 DLL を使う対象とそれ以外の runner は worker の元版対照を使う。
`tests/e2e/medium/reference/verify-source-roster.sh` が固定する。
xUnit v2 と VSTest を併用する対象では、確認済みの adapter（`xunit.runner.visualstudio` の `2.4.5+1caef2f33e`）が一つだけ配備されているとき、worker の UID と adapter の executor URI から TRX の ID を導出する。
全件が一対一に対応し、各 ID の表示名も一致したときだけ単体検査の結果を worker の名簿に載せる。
ID の重複・欠落や表示名の不一致は `Pending` とし、表示名だけで同じテストにはしない。
未確認の adapter では単体検査のテストを `reference/trx/` に分けて記録する。
変異の build の非零終了を一度の記録だけで `CompileError` にするのは、`infrastructure/reference/ReferenceCompilerErrors.cs` が全ての error を source の拒否に帰属できたときだけである。
各 error は Csc が記録し、その csc に渡した source の行を指す必要がある。
error を記録した csc の project と引数の列は、同じ配置で成功した元の build の記録と一致する必要がある。
code は見ないので、`TreatWarningsAsErrors` や analyzer の重大度で error にした診断も方針による拒否に数える。
位置の無い compiler の診断 (参照の欠落、analyzer の例外、generator の失敗)、task が位置を補った error、compiler の外の error、引数が元と異なる csc が一つでもあるか、build が期限を超えたときは、`ReplayReferenceConfirmation.cs` が無変異の build を挟んで変異の build をやり直す。
変異した analyzer は、利用側の csc で例外を出すか csc を落とすことがあり、その失敗は source の行を指さない。
無変異が通って変異がまた失敗すれば変異による失敗なので `CompileError` (段階は `build-reproduced`)、やり直しが通ればその build で判定を続け、無変異も失敗すれば `Pending` にする。
`tests/Mutation.Tests/verifying/ReferenceCompilerErrorsFacts.cs`、`ReplayReferenceConfirmationFacts.cs` と `tests/e2e/medium/reference/verify-reference-build-failure.sh` が固定する。
型付けの事前検査は compile error を減らすための仕組みであり、`CompileError` の発生を無くす保証ではない。

## 検査の実行

変異を織り込んだ assembly は `mutated/<対象名>/` に書き出す。
既定の `strict` は、全変異を不活性にした直列の対照で始めた順をたどる一つの常駐 worker で、変異を通るテストを元の実行と同じ事前状態から走らせる (証明付き共有実行)。
証明できない変異は、変異を事前に有効にした新規 worker に元の全テスト名簿を渡す。
`review` は検証なしに被覆でテストを選び、隔離が必要な変異だけ新規 process を使う。
worker の起動と指示の送信は `infrastructure/workers/WorkerClient.cs` にある。
CLI と worker は、worker ごとに作る Unix domain socket で一行の JSON を交わす。
worker の側の端は接続した worker だけが持つので、worker が落ちれば、並んで起動した別の process やテストのコードが残した process が生きていても、CLI は接続の終わりを直ちに観測する (`infrastructure/workers/WorkerChannel.cs`)。
指示は `infrastructure/workers/protocol/WorkerRequest.cs` が定める `init`、`discover`、`baseline`、`serial-control`、`run`、`step`、`exit` の閉じた直和である。
判定の根拠はこの接続で受けた応答だけで、worker とテストが stdout と stderr へ書いたものは読み捨てる。
`infrastructure/workers/protocol/` は CLI 側の `Mutation` と worker の両方が使う契約で、worker は `src/Mutation.Worker/Mutation.Worker.csproj` の `Compile Include` で source を共有する。

worker はテスト assembly の基盤を `src/Mutation.Worker/hosts/HostSelection.cs` で判別し、`ITestHost` の実装を選ぶ。
判別は `xunit.core.dll` があれば xunit v2、VSTest adapter があれば VSTest adapter、Microsoft.Testing.Platform の実行体なら Platform の順である。
変異 assembly への差し替えは、worker が `AssemblyLoadContext.Default.Resolving` で対象 assembly の名前に変異版を返して行う。
他の依存は、テスト assembly の `AssemblyDependencyResolver` がテストの `.deps.json` から引き、`runtimes/<rid>` の managed 資産と、`ResolvingUnmanagedDll` での native 資産を含めてテスト本来の実行と同じ file を選ぶ。
`.deps.json` が載せない assembly だけをテストの出力 directory の直下から探す。
.NET の host が起動時に決める `AppContext` の値は worker の配置を指すので、`TRUSTED_PLATFORM_ASSEMBLIES` などのテストが読む値をテストの配置を指す値に書き換える (`hosts/TestHostProperties.cs`)。
Roslyn のメタデータ参照をこの一覧から組み立てるテストが、本来の実行と同じ assembly を見る。
所在は `hosts/HostEnvironment.cs` で、`tests/e2e/medium/verification/verify-native-assets.sh` が固定する。

| 基盤 | ホスト | 実行の形 |
|---|---|---|
| xunit v2 | `xunit/XunitTestHost.cs` | `xunit.runner.utility` の in-process 実行で、最初の失敗で打ち切る |
| Microsoft.Testing.Platform | `platform/PlatformTestHost.cs` | テスト実行体の entry point を server mode で起動する。`strict` の対照は全名簿、`review` の被覆帰属は個別 UID。各テストの成否には server の node 通知を使う |
| NUnit と MSTest | `vstest/VstestTestHost.cs` | テスト出力に同梱された VSTest adapter を in-process で実行する |

最初の失敗での打ち切りは基盤ごとに違う。
Microsoft.Testing.Platform では失敗した UID の通知を受けてから `$/cancelRequest` を送る。
テスト実行体の終了コードだけを失敗したテストに結び付けない。
VSTest adapter は `ITestExecutor.Cancel` を使わず、最初の失敗を記録するだけで、残りの被覆テストを走らせ切る。
理由は `vstest/VstestTestHost.cs` の実装コメントにある。
framework 内の並列は、xunit v2 で `MaxParallelThreads` を 1 にし、VSTest の run settings で無効にして、per-test の帰属と変異の活性化を一貫させる。
基盤の三系統の判定一致は `tests/e2e/medium/frameworks/verify-frameworks.sh` が固定する。

`--detection-matrix` を指定すると、CLI は `run` 指示の `AllFailures` を立て、worker は最初の失敗で打ち切らずに求められた全テストを実行する。
xunit v2 と VSTest adapter は一回の実行の中でテストごとの失敗と完了を記録する。
Microsoft.Testing.Platform は一つの `testing/runTests` に複数 UID を渡し、各 node の通知から結果を得る。
記録の型は `src/Mutation.Worker/observation/RunObservation.cs` で、worker は失敗した全テストと結果を観測した全テストの識別子を `RunCompleted` で返す。
`infrastructure/workers/DetectionRows.cs` がそれを変異ごとの `DetectionRow` へ写し、応答が無い run は求めた全テストを未実行とする。
判定は最初の失敗で決まるので、既定の実行と同じ規則である。
`review` でも、static 初期化中またはテストの外で到達した変異は、ロード前にその変異を有効にした新規プロセスで判定する。
通常の被覆もあるという理由で、以前の初期値を持つ共有ホストの失敗を検出行列に足すことはない。
検出行列は前回の判定から得られないため、この指定は `--with-baseline` の継承と再利用を止める。
所在は `application/usecases/run-mutation-testing/RunRequest.cs` である。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorFacts.cs`、`TestingOrchestratorRowFacts.cs`、`DetectionRowsFacts.cs`、`MutationTestingBaselineFacts.cs`、`tests/e2e/medium/detection-matrix/verify-detection-matrix.sh` が固定する。

元のテスト出力で無変異対照を実行し、別の process で全ての変異を不活性にした assembly の被覆を観測する。
テストごとに、結果、所要時間、被覆した変異、probe の呼び出し回数を集め、`infrastructure/workers/BaselineMapping.cs` が `BaselineProfile` へ写す。
元のテストと `strict` の基準実行は名簿を分割しない。
`review` の不活性な基準実行は、テスト数と `--concurrency` に応じて worker に分担できる。
`review` で既知の TUnit が複数 UID を分担する場合は、一つの session の中で `TestContext.Current` の UID に probe を帰属させる。
実行文脈がない hit や分担外の UID は ambient のままなので、特定のテストだけに絞らない。
static 初期化の hit は帰属先があっても隔離の対象に残す。
個別時間には MTP の `time.duration-ms` を使い、通知にない場合は session 全体の経過時間を予算の基準にする。
未対応の runner は個別 session のまま。
共有状態を後続のテストが読む可能性は排除できないため、この帰属は `strict` の独立性の根拠にはしない。
`BaselineShards.cs` が分担し、テストが一件も見つからなければ `PipelineFailure.NoTestsFound` で対象を中断する。
`--exclude-test-trait` の条件は `WorkerLaunchPlan` から worker の init へ渡り、各ホストが発見した名簿を `observation/TestSelection.cs` の一か所で絞る。
MTP は node の `traits`、xUnit v2 は `ITestCase.Traits`、VSTest は `TestCase.Traits` を照合する。
除いたテストは対照、被覆、変異の検査、隔離実行のどれにも現れない。
選択なしの session は除いたテストも走らせるので、条件のある TUnit のホストは全件 session を使わず (`SupportsUnfilteredRoster` が偽)、明示した UID の session で全名簿を走らせる。
単体ソース経路と配備済みの対照の native 実行は、発見した名簿の UID に絞る (`ReferenceRequest.RosterSelection`)。
UID で選べない VSTest の native 実行は `Abnormal` になり、その変異は未判定になる。
元の DLL と不活性な DLL のテスト ID が食い違うか、どちらかの基準実行で一件でもテストが成功しなければ、その対象を `PipelineFailure.WorkerFailed` で失敗とする。
変異のもとでの失敗を元からの失敗と見分けられないためであり、同じテストを使う単体の source の候補も判定しない。
`BaselineProfile` は全件が成功した観測だけを表すので、この後の段は失敗したテストを扱わない。
成功しなかったテストの名前と失敗の記述は `BaselineFailure.cs` が理由に書く。
複数 worker の観測の集計と不正な発見応答の拒否は、`tests/Mutation.Tests/verifying/BaselineExecutionFacts.cs` が実 process の worker を使って固定する。
同じ検査が、テストを発見した worker が最初の分担を受け持つことと、分担を終えた worker へ終了の指示を送ることも固定する。

`domain/services/MutantScheduler.cs` は、直列の対照の無い `strict` では、被覆が無いだけで未被覆と断定しない。
新規 host で全名簿に対する到達を観測する。

証明付き共有実行の根拠は、並列の不活性対照の後に別の新規 worker で全テストを単位ごとに直列に流す対照である (`infrastructure/workers/BaselineWalk.cs`)。
単位ごとに一回の実行要求 (xUnit の `RunTests`、VSTest の executor 呼び出し、MTP の session) で走らせる。
変異は通る単位の時間を払い、状態を書き換えるテストは同じ単位のテストの証明を妨げるので、単位は小さいほどよい。
最小の単位は、fixture か hook を共有する test class か collection で、共有するものがなければテスト一件である。
共有を分けると、変異が fixture の object に残した状態で後のテストが失敗する検出を見逃す。
class でまとめるのは、instance を共有する NUnit の全 class、MSTest の ClassInitialize か ClassCleanup、TUnit の class の範囲の hook か通知の受け手か PerClass の ClassDataSource、xUnit の class fixture のある class である。
collection でまとめるのは、xUnit の collection fixture の定義がある assembly の、collection を宣言した class である (`walking/SharedLifetimes.cs`)。
xUnit v3 の collection の属性が型で指す class は、`CollectionDefinition` が無くても、ほかの assembly にあっても定義になる。
TUnit の data source が作る object の property にも ClassDataSource の object が入るが、作る型は宣言から追えないので、定数でない data source のある class には、test class でない型が宣言した共有を全て及ぼす。
TUnit の hook は参照する library に宣言しても走るので、配置した assembly の metadata を、assembly を読み込まずに調べる (`walking/DeployedLifetimes.cs`)。
TUnit の `TestContext.ClassContext` のように、基盤が class の全テストに宣言なしで渡す object も同じ方法で調べ、それを得る呼び出しがあれば全 class をまとめる。
一つの単位には、テストの時間のほかに実行要求と状態の照合の時間 (数十 ms) が掛かる。
session の中を直列にできる基盤 (xUnit v2、VSTest adapter、`--maximum-parallel-tests 1` を付けた TUnit) では、test class の中の短い method を分けずに合計 100 ms まで束ねる。
TUnit はテストの間の順を持たないので、method を分けて束ねる。
順を宣言したテストどうしは、fixture で決めた単位をさらにまとめた一つの単位に入る (`WalkOrder.Merge`)。
範囲は属性の完全名で見分け、派生した属性も含める。
xUnit の TestCaseOrderer (v3 は TestMethodOrderer も) を test class とその基底、method、collection の定義、assembly のどこかに宣言すれば test class、TestCollectionOrderer (v3 は TestClassOrderer も) を assembly か collection の定義に宣言すれば全テストである。
NUnit の method の Order は fixture、class の Order は fixture を並べる名前空間の suite (入れ子の名前空間の fixture を含み、SetUpFixture なら一つ上の名前空間)、MSTest の DependsOn は宣言した class と依存先の class である。
TUnit の Order を指定した NotInParallel は同じ制約の key の全テスト (派生した属性は全ての NotInParallel のテスト)、Order を指定した ParallelGroup は group に属する全テストである。
二つの範囲に属するテストは両方の範囲を一つの単位につなぐ。
テスト assembly の型を読めないか、順の宣言がある MTP の assembly で test class を引けないテストがあれば、全テストを一つの単位にする。
変異は通る単位の最初の失敗で確定するので、並列の不活性対照で測った所要時間の合計が短い単位から走らせる (`walking/WalkOrder.cs`)。
基盤が続けて走らせる範囲 (collection、test class、method) は並べ替えても続けて走らせ、範囲ごとに短いほうから並べる。
間にほかの範囲のテストを挟むと、基盤のどの順でも起きない途中の状態を見せ、そこでの失敗を検出と取り違える。
テストを並列に走らせる TUnit ではどの順も起こるので、単位だけを並べる。
単位の中は基盤が自ら決める順で走り、単位の間に宣言した順はない。
選んだ順で全テストが成功した対照だけを根拠にするので、並べ替えは証明の根拠を変えない。
宣言していない順で前のテストの残した状態に頼るテストがその順で失敗したときは、別の新規 worker で、束ねられる最大の単位 (test class) を名簿の順に流して採り直す。
単位を走らせた順、テストごとの被覆 (単位の中のテストの外の到達は単位の全テストに帰属させる)、static 初期化中と単位の外の到達、単位の外の fixture や hook を共有するテストを `WalkBasis` に記録する。
単位の外を共有するのは、NUnit の SetUpFixture の名前空間の下、MSTest の AssemblyInitialize か AssemblyCleanup、xUnit v3 の AssemblyFixture、TUnit の assembly か test session の範囲の hook か通知の受け手がある全テストと、class をまたいで共有する ClassDataSource か DependsOn を宣言する class のテストである。
TUnit の assembly と test session の context とほかのテストの一覧、xUnit v3 の `ITestContext.KeyValueStorage` を得る呼び出しが配置した assembly にあれば、全テストが単位の外を共有する。
worker の判別は `walking/SharedLifetimes.cs`、 `xunit/XunitTestHostSteps.cs`、`vstest/VstestUnits.cs`、`platform/PlatformUnits.cs` にある。
TUnit は test class ごとの発見と data source の列挙を process で一度だけ行い、最初の session で console と trace の listener を差し替える。
そこで worker は、直列の対照と順をたどる worker のどちらでも、状態の指紋を採る前にどのテストにも当たらない UID を一つ要求した session を走らせ、基盤を整える (`PlatformUnits.Prime`)。
この session がテストを走らせたり通知や異常を出したりすれば、その worker は順をたどらない。
直列の対照では、TUnit の `TestContext.Current` の UID で hit の持ち主を読む。
TUnit は `[Before(Class)]` などの hook の中でも最初のテストの文脈を `TestContext.Current` に置くので、その文脈の `Execution.TestStart` が未設定か `TestEnd` が設定済みなら、テスト本体の外として持ち主を無しにする (`platform/TUnitContextOwner.cs`)。
持ち主の無い hit (data source の列挙、テストの前後の hook、実行文脈を引き継がない thread など、テストの実行文脈の外の hit) は単位の外の到達とし、その変異を証明に使わない。
持ち主を読めない版の TUnit では記録せず、上の規則に戻る。
data source の列挙を通る変異は、テストの識別子か件数を変える。
単体の source の経路は、差し替えでも増分 build でも変異の下で発見した全テストを走らせ、同じ規則で判定する (`domain/services/ReferenceJudgement.cs`)。
事前活性化した新規 process の worker は、変異の下で発見した名簿に要求したテストが無い (全名簿の要求では件数が違う) とき、変異後の名簿を全件走らせ、応答に `MutatedRoster` を添える (`hosts/PreactivatedRuns.cs`)。
先に試す一部のテスト (`Partial`) の要求では代わりを走らせずに失敗を応え、後に控える全名簿の実行に任せる。
`RunEvidence.Judge` は変異後の名簿を要求として判定し直し、失敗を検出とする。
検出したテストは、要求にあればそのテスト、なければ変異で消えた元のテストとして記録する。
名簿が変わっただけでは検出に数えない。
共有の worker が失敗を応えた変異は、未判定にせず新規 process で確かめ直す (`TestingOrchestratorShared`)。
振る舞いは `RunEvidenceFacts`、`TestingOrchestratorTimingFacts`、`tests/e2e/medium/data-source/verify-data-source.sh` が固定する。
VSTest adapter の worker は、runsettings の `ResultsDirectory` を状態の指紋が見ない worker 専用の directory (`MUTATION_RUNNER_DIRECTORY`) に向ける。
MSTest が最初の実行で作る結果の directory を、テストの残した状態と区別するためである。
どちらの順でも直列では全テストが成功しない場合は記録せず、上の規則に戻る。
`domain/services/MutantSchedulerWalk.cs` は、二つの対照のどちらでも通らなかった変異を走らせずに `NoCoverage` とする。
到達が食い違う変異、static 文脈・static 初期化中・単位の外で到達した変異、単位の外を共有するテストが通る変異は全名簿の隔離にする。
残りは `MutantExecution.Certified` で、被覆テストを単位の順に並べる。
検出行列にはこの実行形を使わない。
`infrastructure/workers/CertifiedWalk.cs` は一つの worker で単位の順をたどる。
被覆する単位の位置では不活性の実行の前後で process の状態の指紋を照合する。
指紋は、対象とテストの状態と、対象が使う第三者の library の状態に分かれる。
対象とテストの状態が変われば事前状態を揃えられないので、その位置では変異を走らせない。
library の状態だけが変わる位置では走らせる。
library の cache や object pool は使うたびに中身が変わり、変わった根だけでは意味のある違いと区別できないからである。
走らせなかった位置より後と、library の状態が変わった位置から後では、その変異の元の実行と違いうる状態から単位が走る。
たとえば一度だけ登録するための条件を変えた変異は、登録の済んだ状態から走ると、元の実行では起きない二重の登録で失敗する。
そこで、これらの位置での失敗も生存も確定しない。
残りの被覆する単位は失敗する単位を探すために走らせ、見つかればその単位だけを、見つからなければ隔離の規則が選ぶ単位を、新規 process で先に試す。
変わらなければ変異ごとに `step` で被覆する単位を走らせ、単位のテストの失敗を検出として確定する。
成功した場合は実行後の状態が事前に戻ったことを確かめ、被覆する全ての単位で成功すれば生存とする。
対象とテストの状態が戻らない場合と応答が得られない場合はその変異を隔離に回し、worker を作り直す。
変異だけが library の状態を変えた一歩は、検出なら確定し、生き残れば後の位置での結果を確定せずに隔離に回す。
変わった根が、それまでの不活性の実行で変わるのを見たことのない根なら、変異が書き換えた設定かもしれないので、判定を確定できる変異を次に走らせる前に worker も作り直す。
それまでの不活性の実行からは、省ける位置も、変異によらず変わる根も学ばない。
結果を確定できない変異は、失敗する単位を探すためだけに同じ worker で走らせ続ける。
Roslyn のように使うたびに pool の中身が変わる library では、変わるたびに作り直すと、たどり直しが時間のほとんどを占めて最後までたどれない。
判定の規則は `WalkLedger.cs` にある。
指紋に見えない状態は、不活性の実行の失敗で確かめる。
変異を走らせた worker で後の位置の不活性の単位が失敗すれば、その worker での成功に基づく生存と途中の扱いを取り下げて隔離に回し、新しい worker で同じ位置から続ける。
確定済みの判定は `RunTally.Withdraw` が消し、保存の追記にも未判定を重ねる。
不活性の一歩を待つ上限は対照の上限 (`TimeoutJudgement.ControlCeiling`) とし、変異の一歩の上限は同じ単位の直前の不活性の所要時間から決め直す。
ほかの走行の負荷で遅れただけの対照が、残りの変異を全て隔離に回すことを防ぐ。
作り直した worker では、前の位置を不活性でたどり直してから続ける。
不活性の実行で対象とテストの状態も library の状態も変えないと確かめた位置は省く。
その位置を走らせても走らせなくても、次の位置の事前状態の指紋は同じだからである。
指紋に見えない状態に頼るテストがあれば、省いた後の不活性の単位が失敗する。
そのときは、それから先のたどり直しで位置を省かない (`WalkReplay.cs`)。
省いたまま成功した位置の判定は、直前の不活性の成功と状態の照合が支える。
検出のあった位置では、変異を全て走らせた後に単位を不活性でもう一度走らせる。
成功すれば検出は直前と直後の成功に挟まれるので確定し、後の失敗でも取り下げない。
失敗すれば、その位置で走らせた変異を全て隔離に回す。
全ての変異の扱いが決まり、今の worker での成功に基づく扱いも残っていなければ、後の位置を走らせずに終える。
生存を確かめた worker では、後の不活性の実行がその対照になるので最後までたどる。
変異を走らせておらず位置も省いていない worker で不活性の単位が失敗すれば順をたどれないので、未決の変異を全て隔離に回す。
隔離に回した理由と件数は `RunProgress.WalkIsolated` で進行表示に出る。
判定は長い単位で滞るので、判定の件数とは別に、終えた位置を単位の所要時間と通る変異の数で重み付けした割合を `RunProgress.WalkAdvanced` で出す (`WalkMeter.cs`)。
隔離に回した変異は、全名簿を走らせる前に、通るテストを含む短い単位だけを別の新規 process で走らせる (`TestingOrchestratorIsolation.cs`)。
選ぶのは `MutantScheduler.LikelyTests` で、直列の対照の単位を分けずに選び、合計を全テストの所要時間の半分までに抑え、全テストが 5 秒に満たない対象では使わない。
単位を分けると、テストが宣言した順や依存を欠き、変異がなくても失敗する列ができる。
static 文脈か単位の外で到達した変異には、同じ file の変異を通るテストも選ぶ。
その実行でテストが失敗し、変異のない新規 process で同じ列が成功すれば、検出とする。
元のテストに決まった順はないので、選んだテストを先に、残りを後に並べた全名簿の実行も元の実行の一つであり、その先頭の失敗は全名簿の検出になる。
対照は同じ列につき一度だけ走らせる。
対照が失敗した場合と選んだテストが全て成功した場合は何も決めず、全名簿を別の新規 process で走らせる。
順をたどる間に変異の下で成功したテストは、選んだ列から外す。
順をたどる間に失敗した単位があれば、選んだ列の代わりにその単位だけを試す。
`--strict-concurrency N` で 2 以上を指定したときだけ、計画を被覆テストの数で均した N 組に分け、組ごとの worker が全ての単位をたどる (`TestingOrchestratorWalk.cs`)。
新規 process の検査も N lane になる。
状態の指紋は worker の `walking/` にある。
static field から辿れる object graph、環境変数・作業 directory・culture などの大域設定、テスト assembly の directory と worker 専用の一時 directory (`TMPDIR`) の一覧を hash にする。
根は、変異 assembly、テスト assembly、テストの `deps.json` が project として載せる assembly と、変異 assembly が参照をたどって使い得る第三者の library の全 static field である (`StateRoots.cs`、`StaticRootFields.cs`)。
generic 型は、変異 assembly とテスト assembly の metadata の TypeSpec に現れる閉じた型を根にする。
テスト実行の基盤の assembly、テスト assembly だけが使う第三者の library、compiler の cache は根にしない。
対象とテストの assembly は最初の採取で全て読み込み、根を持つ型の初期化子は根を見つけた時点で走らせる。
後のテストが初めて使った型の初期化を、状態の変化と取り違えないためである。
object の中身は、型を定義した側の状態とみなす (`GraphHash.cs`)。
library の static field から対象の object に辿り着けば、その中身は対象の状態に入る。
標準の型と配列と文字列と第三者の値型は、辿り着いた側ごとに一度ずつ読み、その側の状態とみなす。
全ての根を一回の走査で辿り、二度目に辿り着いた object は、最初に辿り着いた根とその中の順の番号で表す。
library の根が別の library の根と共有する object は、番号の代わりに同一性で表し、cache が伸びただけで無関係な根まで変わったことにしない。
根をまたぐ共有と、中身の等しい別の object (文字列も含む) は区別される。
番号は側ごとに振るので、library の cache が伸び縮みしても対象とテストの hash は変わらない。
library の object から初めて辿り着いた対象の object にはその場で対象の側の番号も振るので、library を通してだけ辿れる対象の object どうしの参照も対象の hash に現れる。
番号の対応が library の番号でしか表せない関係は、library の状態の変化として報告する。
辿る object が 200 万を超えれば残りを読まず、照合のたびに対象とテストの状態が変わったとみなす。
標準の collection が変更のたびに進める番号 (`_version`) は読まず、標準の collection の列挙子は、作った後に collection が変わって無効になったかだけを読む (`GraphFields.cs`)。
中身の読み取りは、型ごとに field の番地から直接読む手続きを実行時に生成する (`GraphReader.cs`)。
照合は一歩ごとに全ての根を辿り直すので、反映で一つずつ読むと、変異の実行より照合のほうが長くかかる。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorWalkFacts.cs`、`TestingOrchestratorWalkStateFacts.cs`、`TestingOrchestratorWalkLibraryFacts.cs`、`TestingOrchestratorLikelyFacts.cs`、`MutantSchedulerWalkFacts.cs`、`tests/Mutation.Tests/worker/WalkOrderFacts.cs`、`DeclaredOrderFacts.cs`、`GraphHashFacts.cs`、`GraphHashIdentityFacts.cs`、`tests/e2e/medium/verification/verify-walk.sh`、`verify-fixtures.sh`、`tests/e2e/medium/frameworks/verify-frameworks.sh` が固定する。

以下の被覆による絞り込みは `review` の動作である。
被覆するテストが無い通常の変異は走らせずに `NoCoverage` とする。
テストの予算は被覆テストの所要時間の合計の 2 倍に 2000ms を加えた値である。
被覆を一つの session で採った対象ではテストが並列に走り、合計は実際に掛かる時間を大きく超えるので、session 全体の実測を合計の上限にする。
上限がないと、終わらない変異一件を待つ時間が並列の度合いだけ延びる。
要求の順序と runner が実際に実行する順序は区別する。
`--prior-killers-first` は要求の順序を変えるだけで、判定を継承する指定ではない。
static 初期化の文脈にある変異と、テスト境界の外か static 初期化の区間で hit した変異は、隔離を必要とする候補として扱う。
隔離は、環境変数 `MUTATION_SWITCH` で事前に活性化した新規 process で実行する。
値は `<変異の連番>@<変異 assembly の宛先>` で、宛先は変異 assembly を作るたびに新しくし、埋めた切替クラスは自分が宛先のときだけ従う (`InjectionContract.cs`)。
環境変数はテストが起動する子 process にも届くので、宛先がないと、別の変異 assembly を自分で作って動かすテストや、中で変異テストを走らせるテストが、変異と無関係に失敗する。
assembly の名前は、中で走る変異テストの対象と同じになり得るので宛先に使わない。
worker は環境変数を読まず、渡されたはずの指示を `init` で受け取り、読み込んだ切替クラスが同じ指示に従っていなければ失敗を返す (`SwitchAccessor.cs`)。
変異を活性化し損ねた実行を生存と判定しないためである。
新規 process が走らせるテストは、static 初期化の区間で hit したテスト、被覆テスト、同じファイルの変異を被覆するテスト、全ての passing テストの順で、それぞれ所要時間の昇順に並べる。
通常の被覆もある場合は、そのテストを隔離側の列に含める。
同じテストを共有側でもう一度実行しない。
実行形は `MutantExecution.Resident`、`Isolated`、`Certified` のいずれかである。
同時に動く worker の数は、lane の上限に加えて `MemoryAdmission` がメモリの空きでも抑える。
共有 worker、証明付き共有実行の順をたどる worker、変異ごとの新規 worker が、一つの入場の枠を分け合う。
空きには、cgroup の各段の `memory.max` と `memory.high` までの残りと機の `MemAvailable` の最も小さい値を使う (`HostMemory.cs`)。
`memory.high` は強制終了の線ではないが、超えると kernel が確保のたびに回収を待たせ、systemd-oomd が走行ごと止めることもあるので、上限に数える。
worker 一つ分の必要量は、変異のない全テストの実行で測った常駐メモリの最大 (`BaselineProfile.HostPeakBytes`) にする。
どちらかを測れない機では待たせない。
動いている worker が無ければ、空きが足りなくても一つは起動する。
共有 worker が上限を超えた変異の確かめは、その worker の枠を返してから始める (`TestingOrchestratorShared.cs`)。
枠を持ったまま新規 worker の入場を待つと、lane どうしが互いの枠を待ち合う。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorAdmissionFacts.cs`、`WorkerAdmissionFacts.cs`、`HostMemoryAvailableFacts.cs` が固定する。
lane が一つのときは、`IsolationRunsStaging.cs` が次の計画の worker を今の計画の実行中に起動し、初期化 (テストの発見) まで済ませておく。
先に起動した worker は同時本数とメモリの枠を一つ占め、枠が空いていなければ起動しない。
その枠は仮の枠で、出番の前に別の worker (共有 worker、対照、全名簿の実行、期限の確かめ) がメモリの枠を待つと、`MemoryAdmission` が先に起動した worker を止めさせて枠を返させる。
`--exclude-static` を指定すると、構文上 static の文脈にある変異と、テスト境界の外か static 初期化の区間で hit した変異を、通常の被覆テストがあっても `Ignored` にして score の母数から外す。
`--validate-survivors` を指定すると、今回の実行で `Survived` になった隔離でない変異を、`VerifyMutants.cs` が新規 process で再検証して結果を重ねる。
`strict` の生存は証明付き共有実行か新規 process で決まるので、CLI は `strict` との組み合わせを受け付けない。
前回から継承した `Survived` は、再検証の対象に入らない。
振る舞いは `tests/Mutation.Tests/verifying/MutantSchedulerFacts.cs` と `VerifyMutantsFacts.cs` が固定する。

共有 worker が活性の変異の枝へ一度も到達しなかったことを `RunCompleted.Reached == false` で報告した場合、`TestingOrchestrator.cs` は生存・検出のどちらも新規 process で再判定する。
この条件で検出を返した共有 worker は破棄し、次の共有実行の直前に新しい worker を起動する。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorFacts.cs` が固定する。
この検査は、本物の `WorkerClient` が `tests/Mutation.ScriptedWorker/` の実 process と往復し、判定・`WorkerRestarts`・worker process の残り方で確かめる。

無限走行は probe の呼び出し回数の上限で即断する。
上限は `domain/services/HitLimits.cs` が、実行するテストの baseline の probe 回数の最大値に 200 を掛けて 100,000 を足した値にする。
上限を超えると、注入クラスが目印付きの例外を投げて worker が `hitlimit` を返し、その run を打ち切る。
上限への到達は時間超過の証拠ではないので判定にはせず、上限を持たない新規 process で、時間の予算まで待って確かめる。
probe を通らないループと、例外を握り潰す包括的な catch は、実行時間の予算に応答の猶予 5 秒(`RunDeadlines.cs`)を足した期限と worker の終了で捕らえる。
際限なくメモリを確保する変異は、下に述べる常駐メモリの上限で捕らえる。
`HitLimits` の値は `tests/Mutation.Tests/verifying/VerdictVocabularyFacts.cs` が固定する。

判定は `infrastructure/workers/RunEvidence.cs` だけが決める。
worker が返した結末の値は、要求したテストの完了と失敗の識別子で裏付けられたときだけ判定にする。
テストの観測を得られなかったやり取りは、`VerdictInterpretation.cs` が期限か常駐メモリの上限の超過の候補か、理由付きの未判定に分ける。
`Killed` の根拠は、元の対照を通ったテストの識別可能な失敗である。
runner の非ゼロ終了だけでは検出にならない。
`Survived` の根拠は有効な変異に対する要求テストの完了であり、空の名簿や不足した応答は根拠にしない。
期限か常駐メモリの上限の超過と取り消しを除き、worker の途中終了、応答の欠落、明示的な失敗応答、host 初期化失敗は `UnjudgedCause.RunnerFailure` にする。
ただし応答を返さず終了した worker は、下の確かめで落とすテストを一件に絞れれば検出にする。
この未判定は検出にも未検出にも数えず、`Pending` として報告し、`unjudgedBy.runnerFailure` に数える。
取り消しを受けた後の結果は、どの場合も採らない。
期限か常駐メモリの上限を超えて止めた worker は、終了済みでも `Killed` でなく `TimedOut` として扱う(`WorkerExchange.Overrun`)。
共有 worker の応答が判定を裏付けなかったとき(probe 上限、欠けた完了、未知の結末)と、活性の変異の枝へ入らなかったときは、process に残った状態を疑い、新しい process で判定し直す。
端末出力から検出テストを推定しない。
worker の異常終了は、落とすテストを実行し直して特定する。
報告では `killedBy` が runner の識別子を持ち、`testFiles` が表示名との対応を持つ。
`tests/Mutation.Tests/verifying/RunEvidenceFacts.cs`、`VerdictInterpretationFacts.cs`、`TestingOrchestratorStartFailureFacts.cs` が固定する。

期限切れの `TimedOut` は、競合で遅れただけの変異を検出に数えないよう、`TimeoutAdjudication.cs` が確かめ直す。
期限は基準実行の所要時間から決めた固定の値なので、機が基準より遅ければ無限走行でない変異も超えるためである。
超えた変異ごとに、変異のない同じテスト列を新規 process で走らせる対照の実行(`IsolationRuns.ControlAsync`)で、今の機での所要時間を測り直す。
対照は終わるはずの実行なので、変異の予算の 5 倍と 5 分の長い方まで待つ(`TimeoutJudgement.ControlCeiling`)。
対照の所要時間から基準実行と同じ式で予算を作り直し(`TimeoutJudgement.Rebudget`、最初の予算より短くはしない)、新規 process で変異をもう一度実行する。
終われば再実行の判定を採り、また期限を超えたときだけ検出に数える `TimedOut` にする。
対照が待つ間に終わらなければ、変異のないテストさえ終わらない機なので、`UnjudgedCause.ContendedTimeout` の未判定にし、検出にも未検出にも数えない。
固定の予算に対照が収まるまで待って測り直す形は採らない。
予算の側が今の機に合わないと、どれだけ待っても収まらず、期限を超えた変異の数だけ待ちが重なるためである。
Stryker.NET、StrykerJS、PIT は倍率と定数の固定の期限で超過をそのまま timeout とし、忙しい機への手当ては定数を人が大きくすることだけなので、この確かめ直しは持たない。
費用は、期限を超えた変異ごとの新規 process 二本(対照と再実行)である。
予算の基になる全テストの所要時間は `BaselineProfile.SuiteMs` が必ず持つ。
切替 DLL を使わない対象の名簿はテストごとの所要時間を持たないので、native 実行全体の所要時間を使う。
単体ソースの差し替えの期限切れ(`SourceFallbackSwapRun.cs`)も、元の bytes の対照を同じ長さまで待ち、同じ式の予算で再実行する。
worker の異常終了の確かめ(`CrashAdjudication.cs`)が走らせる対照と部分のテスト列も、同じ予算を使う。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorTimeoutFacts.cs` と `TimeoutJudgementFacts.cs` が固定する。
競合で判定できなかった変異の所要時間には、対照の実行に費やした時間が入る。

変異の下でテストを走らせる process には常駐メモリの上限を課す。
コレクションへ追加し続けるループのように際限なく確保する変異は、期限が来る前に機のメモリを使い切り、同時に走るほかの実行と利用者の process を巻き込むためである。
上限は、変異のない全テストの実行で測った常駐メモリの最大の 2 倍に 1 GiB を足した値にする(`domain/services/MemoryJudgement.cs`)。
基準実行の process 木を 250 ms ごとに測り、最大を `BaselineProfile.HostPeakBytes` に残す。
process 木は、今ある process それぞれの起動からここまでの最大(`/proc/<pid>/status` の `VmHWM`)の合計で測る(`HostMemory.cs`)。
今の常駐メモリを測ると、測定の間に確保して返した分を基準が見落とし、上限が測る時機で変わる。
fork の後に exec していない子は、直接の親の最大を超えた分だけを足す。
その子の `VmHWM` は親と共有するか親から写した分を含み、全て足すと、テストが子 process を起こす途中で測った木が親の分だけ二重になって、上限の超過と誤る。
変異の実行も同じ間隔で同じ値を測り、上限を超えたら、終わりかけの worker も含めて止める(`HostSampling.cs`)。
常駐メモリを測れない Linux 以外の機では上限を課さない。
runtime の `GCHeapHardLimit` は使わない。
GC の動きと例外の経路が変異のない実行と変わり、確保の失敗を握り潰すテストでは検出が生存に化けるためである。
cgroup や `ulimit` は、使えるかと数え方が機ごとに違い、子 process を含む木の実測と揃わないので使わない。
共有 worker は先に走らせた変異の残りを抱えているので、上限の超過もすぐには検出に数えず、期限切れと同じ手順で確かめる。
対照には上限を課さずに今の常駐メモリの最大も測り、同じ式で上限を作り直し(最初の上限より小さくはしない)、また超えたときだけ `TimedOut` にする。
止まらない変異を期限で捕らえるかメモリで捕らえるかは機の速さで決まるので、状態は分けず、超えた上限を `statusReason` に書く。
単体ソースの差し替えの実行(`SourceFallbackSwap.cs`)も同じ手順で確かめる。
元の成果物へ増分 build した変異の実行と `reference` では、期限と同じく確かめ直さず、理由が `mutant-memory` の未判定にする。
振る舞いは `tests/Mutation.Tests/verifying/MemoryJudgementFacts.cs`、`HostSamplingFacts.cs`、`TestingOrchestratorMemoryFacts.cs` と `tests/e2e/medium/verification/verify-memory.sh` が固定する。

run の応答を返さず終了した worker は、無限再帰の stack overflow のように変異が test host ごと落とした疑いがあるので、`CrashAdjudication.cs` が確かめる。
共有 worker で落ちた変異は、process 内に残った状態が落とした疑いもあるので、まず新規 process で走らせ直し、そこでも落ちたときに確かめる。
変異のない同じテスト列を新規 process で走らせる対照の実行が全テストを成功させなければ、環境の失敗として `RunnerFailure` の未判定にする。
成功すれば、変異の下でテスト列を半分ずつ新規 process で走らせて落ちる側へ絞り、一件まで絞れたらそのテストの `Killed` にする。
部分の実行が失敗したテストを示せば、その検出を採る。
対照から作り直した期限か常駐メモリの上限を超えれば `TimedOut` にする。
期限か上限を超えた変異が、測り直した資源での再実行で応答を返さず終了したときも、同じ手順で確かめる。
深い再帰は stack を使い切る前に最初の期限に届くことがあるためである。
どちらの半分も落ちなければ、テストの組み合わせか実行ごとに変わる原因なので `RunnerFailure` の未判定にする。
最初から一件のテスト列は、もう一度走らせて落ちたときだけ検出にする。
検出行列の行は、絞ったテストだけを失敗、他を未実行とする。
費用は、落ちた変異ごとの対照の実行一本と、テスト数の二を底とする対数の倍ほどの部分の実行である。
PIT は実行中に JVM が落ちた変異を `MEMORY_ERROR` や `RUN_ERROR` として検出に数えるが、落とすテストを特定せず、環境の障害による終了とも区別しない。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorCrashFacts.cs` が固定する。

## 取り消し

`run` は `src/Mutation.Cli/commands/TerminationSignals.cs` で SIGHUP、SIGINT、SIGTERM を受け、最初の一回を取り消しの要求(`CancellationToken`)に変える。
二度目の要求は既定の動作へ譲り、process を強制的に終える。
`timeout` は一度の停止を子 process とその group の両方へ送るので、最初の信号から 1 秒以内に重なった信号は同じ要求として受け流す。
要求は `RunMutationTesting.ExecuteAsync` から `TargetRun`、`VerifyMutants`、`IWorkerRuns` の `ExecutionControl` を通って、`TestingOrchestrator` と `WorkerClient` に届く。
`WorkerClient.SendAsync` は、応答を待つ間に要求を受けると worker process を殺して返す。
`TestingOrchestrator` は、要求の後に新しい変異へ取りかからず、実行中だった変異の結果を採らない。
実行中だった変異は `UnjudgedCause.Interrupted`、取りかからなかった変異は `UnjudgedCause.NotRun` の未判定になり、`RunTally.Abandon` が記録する。
`TargetRun` は確定した判定と未判定を保存に畳み、`RunMutationTesting` は止まった走行でも報告を書き出す。
取り消しの要求を受けた後に始まる対象は、`PipelineFailure.Interrupted` で判定に至らなかった対象として記録する。
baseline は worker を止めて失敗として返し、`TargetRun` が `Interrupted` に直す。
build と変異の生成は要求を受けても終えるまで走り、その後の段階の前で止まる。
終了コードは `RunCommand.cs` が決め、取り消しで止まった走行は信号に対応する 129(SIGHUP)、130(SIGINT)、143(SIGTERM)である。
SIGKILL は受け取れないので、止まった走行の判定は追記の記録(継承の節)だけが残す。
振る舞いは `tests/Mutation.Tests/verifying/TestingOrchestratorCancellationFacts.cs`、`TestingOrchestratorStartFailureFacts.cs`、`RunMutationTestingCancellationFacts.cs`、`BaselineExecutionFacts.cs` が固定し、信号を受けた走行全体は `tests/e2e/medium/interruption/verify-interruption.sh` が固定する。

## 入力の置き換わり

走行の間に、同じ作業コピーで別の build や clean が動くと、前半の変異は元の版、後半の変異は別の版で判定され、消えたファイルは起動の失敗として現れる。
判定が一つの版に対するものであることを保つため、`MutationSource` は build の後に入力の内容を捕捉し(`IFingerprints.Observe`)、`TargetRun` は段ごとに今の内容と照合する。
範囲は二つある。
`InputScope.Deployed` は、テスト assembly とその `deps.json`、`runtimeconfig.json`、`deps.json` が挙げて配備されているファイルである。
`InputScope.Everything` は、それに対象とテストと参照先の project の build の入力を加える。
織り込んだ assembly の実行は配備済みのファイルだけを読むので `Deployed`、変異の生成と、ソースを読み直す単体の build は `Everything` を前提にする。
走行の間にソースを編集しても、織り込んだ変異の判定は続く。

判定の段では `InputGate.cs` が、判定が確定するたびに照合してから記録へ追記する。
置き換わりを見つけると段を止め、それより後の判定を採らず、残りの変異を `UnjudgedCause.InputsChanged` の未判定にする。
前に確定した判定は、捕捉したときの内容だけから得たので残す。
一度伝えた判定が、置き換わった後に取り下げられるか別の判定に代わったときは、どちらも採らずに記録から取り下げる。
判定の前の段(変異の生成、元のテストの実行)と、全体の再構築の照合の後で見つけると、残せる結果がないので `PipelineFailure.InputsChanged` で対象を失敗とし、次の対象へ進む。
ファイルを読み書きできない例外は、入力が置き換わっているときだけその理由に直し、他は隠さない。

照合は、長さ、更新日時、状態の変更日時(ctime)、inode が捕捉したときと同じファイルを読まない(`FileStamps.cs`)。
更新日時は書き換えた後に戻せるので、戻せない ctime も比べる。
違うファイルだけ内容の hash を求めるので、同じ内容での書き直しは置き換わりにならない。
ファイルの監視の通知(`FileSystemWatcher`)は使わない。
通知は遅れて届き、溢れると失われるので、判定を採る時点で置き換わっていないことの根拠にならない。
入力を走行専用の置き場へ写してから判定する形も採らない。
テストが配備先の位置から辿るファイルとプロジェクトの配置が変わり、元のテストと同じ実行にならないためである。
振る舞いは `tests/Mutation.Tests/verifying/InputWatchFacts.cs`、`InputsChangedFacts.cs` と `tests/e2e/medium/interruption/verify-interruption.sh` が固定し、見つけられない置き換わりは [limitations.md](limitations.md) にある。

## 継承

保存は、継承を求めない走行も含めて、全ての走行が対象ごとに `work/<対象名>/snapshot.json` へ書く。
入力の同一性も全ての走行が求めるので、止まった走行も、普通に終えた走行も、次の `--with-baseline` の継承元になる。
`--with-baseline` は以前の判定を再利用する。
`review` は全体の再構築と変異ごとの継承を使う。
`strict` は全体の再構築をせず、二つの対照と直列の対照を毎回実行してから、変異ごとの継承だけを使う。

一件の対象の判定は `TargetRunJudge.cs` の `JudgeAsync` が、計画、継承、残りの実行、照合、保存の順に進める。
織り込んだ assembly で判定する変異と、単体の source で判定する変異は、同じ継承、同じ追記の記録、同じ照合を通る。
`strict` は、継承した判定から無作為に 1 割(最低 1 件)を選んで今回も実行する(`InheritanceAudit.cs`)。
検出、未検出、compile の失敗、未判定の区分が一件でも食い違うか、一件も比べられなければ、継承を全てやめて残りも実行する。
食い違いを見つけた時点で、記録を今回確かめた判定だけに置き換える。
照合の終わりまで待つと、その前に走行が止まったとき、否定した判定を次の走行が継承するためである。
実行し直した標本は、今回の判定を報告する。
負荷で測れないなどの理由で比べられなかった標本は、継承した判定のままにする。
`--recheck` は、実行で判定した変異を、計画の新規 process での全件検査の実行形でテストの順を逆にして判定し直す (`VerifyMutantsRecheck.cs`)。
検出と未検出が食い違えば `UnjudgedCause.Unstable`、判定し直しが確定しなければ `RunnerFailure` の未判定にする。
一回目の判定は記録に追記せず、判定し直す前に走行が止まれば未判定で報告する。
方式の名前に `+recheck` が付き、付けない走行とは判定を継承し合わない。
保存と再利用の所在は `infrastructure/snapshot/` にある。
再利用には、全体の再構築と変異ごとの継承の二つの経路があり、どちらも、入力の同一性が前回と一致することを条件にする。

同一性は `infrastructure/fingerprint/CompilationFingerprint.cs` が、`InputClosure.cs` の記述から計算し、`ReuseIdentity` として返す。
次の三つがある。

- 閉包(`Closure`)は、対象の compile とテストの実行の入力の同一性である。
  変異 assembly で得た判定の継承の条件にする。
- 全体の指紋(`Fingerprint`)は、閉包に、対象のソースごとの変わった行の範囲と、`--since` が選んだ候補の範囲の鍵を加える。
  全体の再構築の条件にする。
- 単体の source の同一性(`Replay`)は、閉包に、テストと参照先の project の project file、ソース、compile の入力と引数を加える。
  単体の source での検査はこれらの project も build し直すので、その判定の継承と、その判定を含む保存の再構築と、中断からの再開の条件にする。
  参照先に compile の記録が無いか確かめられない入力があれば、同一性の代わりにその入力を持ち、変異 assembly で得た判定だけを継承する。

閉包には、csc 引数の文字列と、ソース、additional file、embed する file、analyzer config、参照する assembly、analyzer と generator、resource、署名の鍵の内容を含める。
テスト assembly の directory の全 file の内容を含め、`TestResults` という名前だけでは除外しない。
除外するのは engine が所有する作業 directory だけで、それがテスト assembly を含む場合は再利用を止める。
起動する dotnet host、worker の配備 directory 全体(runtimeconfig、deps、依存 DLL を含む)、engine と compiler の assembly の内容も含める。
`RunMutationTesting` は `IWorkerRuns.Host` を一度読み、同じ `WorkerHost` を同一性の計算と実際の起動に渡す。
走行ごとの共通入力は `IFingerprints.Capture` で採り直し、runtime の版と識別子、OS の版、環境変数の名前と値、作業 directory、構造化した設定を含める。
設定には `--exclude-test-trait` の正規化した条件を含める。
条件の違う保存は、除いたテストが出した判定を含みうるので、全体の再構築にも変異ごとの継承にも中断からの再開にも使わない。
設定の列は JSON の配列で記述し、一要素内の区切り文字と複数要素を混同しない。
環境変数は hash にだけ使い、値を平文で保存しない。
起動した session、端末、shell の一回分だけを名指す環境変数(`INVOCATION_ID`、`SSH_CONNECTION`、`SHLVL` など)は、同じ command でも起動のたびに変わる。
`ChildEnvironment` はこれらを、build、検査器、worker のどの子 process にも渡さず、同一性にも含めない。
渡さずに除くので、同一性が同じ二つの走行でテストの見る環境は同じである。
何も継承できなかった走行は、保存がない、前回の走行が入力を確かめられなかった、今回の入力に確かめられないものがある、走行の共通入力が違う、対象の入力が違う、のどれかを `InheritanceGap` で伝える。
共通入力の hash は、この区別のためだけに `SnapshotDocument.RunIdentity` に保存する。
確かめられない入力が一つでもあれば、同一性の代わりにその path と理由を `UnverifiedInput` で返す。
その走行は何も継承せず、保存も継承の根拠を持たない。
再開記録を使う走行は、同じ path と理由を示して始めない。
test 出力と worker の directory にあるだけの socket、名前付き pipe、device、指す先の無い link は、読んで決まる内容を持たない。
確かめられない入力とせず、種類か link の指す先を閉包に入れる。
compile の入力や worker の実体がこれらに置き換わっていれば、確かめられない入力とする。
どちらも開く前に `FileStamps.SpecialKind` で見分ける。
名前付き pipe は、書き手がいなければ開くだけで止まる。
同一性は `PreparedTarget` から `VerificationRequest` と `SnapshotSaveRequest` を通り、`SnapshotDocument` に保存される。
閉包がテスト assembly と全ソースの内容を含むので、保存は file ごとの内容の hash を別に持たない。
入力の hash は、置き換わりの見張りの捕捉と同じ読みの結果を使う(`IFingerprints.Observe`)。
別々に読むと、間に置き換わった入力が同一性と捕捉で食い違うためである。
判定を確定できなかった変異が残る保存も、同一性を持つ。
指紋の計算はテスト出力と参照 assembly の内容を読むが、数百 file、100 MB で 1 秒に満たないので、走行の指定で省かない。

全体の再構築は、build と対象の特定の後、変異の生成より前に判定する。
全体の指紋が前回と一致し、保存が単体の source の判定を含むなら単体の source の同一性も一致すると、`SnapshotReconstruction.cs` が変異の生成、compile、baseline、テスト実行を全て省いて前回の判定を復元する。
変異 assembly は指紋が捕捉した入力だけから決まるので、その hash は照合しない。
報告は source を読み直して書くので、照合の後に入力が置き換わっていれば、前回の結果を報告せずに対象を失敗とする。

全体が一致しないときは、baseline の後に `SnapshotReuse.cs` が変異ごとに判定を継承する。
継承する変異は、閉包が前回と一致する保存の中で、ファイル内の変異列の演算子と位置と置換が前回と一致し、判定の経路(織り込みか単体の source か)が同じものに限る。
単体の source で判定する変異では、単体の source の同一性も一致することを求める。
さらに、その判定を決めるテストの集合が、前回と同じことを求める。
判定を決めるのは、到達を観測した変異では到達したテストであり、観測していない変異と単体の source で判定する変異では元の名簿の全件である。
`strict` の不活性対照はテストごとの被覆を採らないので、直列の対照の被覆で照合する。
継承するのは `Killed`、`Survived`、`TimedOut` と、単体の source の `CompileError` と、今回も到達を観測していない変異の `NoCoverage` である。
`CompileError` はテストが決める判定ではないので、名簿を照合しない。
設定、他のファイル、参照する assembly、analyzer と generator、additional file、analyzer config、テストの補助 file のどれが変わっても閉包の同一性が変わるので、継承しない。
同一性を持たない前の版の保存も、継承しない。
今回の観測だけで決まる分類(織り込みの拒否、到達を観測した対照から決まる `NoCoverage`、除外、計画の前提を欠く未判定)は、前回の判定より優先する。
振る舞いは `tests/Mutation.Tests/verifying/InheritanceFacts.cs`、`InheritanceAuditFacts.cs`、`SnapshotReuseFacts.cs`、`SnapshotStoreFacts.cs`、`VerifyMutantsResumeFacts.cs`、`tests/Mutation.Tests/mutating/CompilationFingerprintFacts.cs`、`tests/e2e/medium/reuse/verify-reuse.sh`、`verify-strict-reuse.sh` が固定する。
閉包が見ない入力は [limitations.md](limitations.md) にある。

判定の確定ごとに、`SnapshotJournal.cs` が保存に並べた `work/<対象名>/snapshot.verdicts.jsonl` へ一行ずつ追記する。
一行目は、実行の前に分かっている判定(計画だけで決まった判定と継承した判定)を持ち、これから実行する変異を未判定の `Pending` で置いた保存の全体である。
二行目からは、確定した判定の一件ずつである。
記録には、判定の前に求めた同一性を書く。
走行の間に入力が置き換わっても、前の内容で得た判定が新しい内容に結び付くことはない。
一行を書くたびに flush するので、process が殺されても書き終えた行は残る。
次の実行では `SnapshotStore.Load` が、この記録があればそれを優先して保存を復元する(`SnapshotJournalReplay.cs`)。
書き終える前に殺された最後の行は捨てる。
走行が終わると `TargetRunJudge.cs` が最終の判定を保存し(`IVerdictJournal.Commit`)、記録を取り除く。
`Pending` が残る保存は、全体の指紋を持たないので、全体の再構築に一致しない。
`Pending` が前回の結果として再利用されることはなく、確定した判定だけが変異ごとの継承で次の実行に残り、残りの変異だけが実行される。
`--detection-matrix` の実行は継承を使わないので、この記録から続きを実行することはできない。
振る舞いは `tests/Mutation.Tests/verifying/SnapshotJournalFacts.cs`、`SnapshotStoreFacts.cs`、`VerifyMutantsResumeFacts.cs` が固定する。

## 出力の配置

出力 directory の配置は `application/usecases/run-mutation-testing/RunLayout.cs` が一点で所有する。
次の表の path は `--output` で指定した出力 directory からの相対であり、リポジトリ直下の作業記録用 `work/` とは別である。

| 置き場 | 内容 |
|---|---|
| `work/` | 対象間で共有する build の中間物と binlog。build から外した対象の試験 project は含まない |
| `work/<対象名>/` | 対象ごとの判定の保存 `snapshot.json`、走行の間だけ残る追記の記録 `snapshot.verdicts.jsonl`、テスト実行体の成果物 |
| `mutated/<対象名>/` | 変異 assembly と、失敗時の `failed-sources/` |
| `since/work/<対象名>/`、`since/mutated/<対象名>/` | `--since` を指定した実行の保存と変異 assembly |
| `selections/<鍵>/work/<対象名>/`、`selections/<鍵>/mutated/<対象名>/` | `--mutate`、`--operators`、`--ignore-operators`、`--ignore-methods` を指定した実行の保存と変異 assembly。鍵はそれらの指定から求め、`--since` と併せると `since/selections/<鍵>/` に置く |
| `run-<識別子>/` | `--keep-work`、`--evidence`、`--checkpoint`、`--resume` のどれも指定しない実行の、上の表の中間物。判定の保存だけは入れない |
| `run.lock` | 出力先を使う走行を一つに限る占有の file。走行が終わっても残るが、process が終われば OS が占有を手放す |
| `reference/` | `reference` コマンドの候補の一覧と判定の記録と、`reference` コマンドどうしの占有の `run.lock`。`run` とは占有を分ける |
| `reports/` | 対象をまたいで一つの `mutation-report.json`、`mutation-report.sarif`、`timings.json` |

`run-<識別子>/` は、全件の判定を終えて報告を公開した実行が自分の分だけを消し、判定の保存と報告だけを残す。
それ以外の終わり方では診断のために残し、場所を stderr に書く(`RunCommand.cs` の `RunWithTemporaryWorkAsync`)。
`--since` の実行は、全量の実行の保存と変異 assembly を上書きしないよう、`since/` の下に置く。
`--mode`、`--validate-survivors`、`--exclude-static` などの判定の設定だけが違う実行は同じ置き場を共有するが、設定は入力の閉包の同一性に入るので、これらを切り替えた実行は、前回の保存を継承も再構築もせず、保存を上書きする。

## 報告

`reports/mutation-report.json` は mutation-testing-elements の report schema の書式で、`infrastructure/reports/StrykerReport.cs` が書き出す。
変異の id は `<対象名>:<連番>` で修飾して対象をまたいで一意にする。
`sourceEdit` があれば、元ファイルのバイト列の SHA-256 が `documentSha256` に一致することを確認し、BOM を除いて復号した文書の UTF-16 位置 `start` から `length` 単位を `text` に置換すると単体変異を再現できる。
位置は0始まり。
改行、元の符号化、BOM の有無を保つ。
`location` と `replacement` は表示用で、本文先頭への挿入や長い編集の再現には使わない。
元のバイト列と照合できない場合、このフィールドは出力しない。
`killedBy` は失敗したテストの報告内 ID、`coveredBy` は実際に baseline で到達したテストの ID であり、実行を計画しただけのテストは含めない。
`testFiles` で表示名と runner の `runtimeId` を引ける。
複数対象の報告では同じ runner UID が重なり得るため、報告内 ID に対象名を加える。
行列では `plannedTestIds`、`notRunTestIds`、`testsCompleted` で完了と欠落を区別する。
失敗したテストを特定できない process 停止は `Pending` とし、検出テストを作らない。
各変異の `proof` は判定を確かめた方法で、`StrykerReportProof.cs` が決める。
`walk` (証明付き共有実行)、`isolated` (新規 process)、`shared` (review の共有 worker。事前状態を確かめない)、`source` (単体ソース)、`compiler` (一括コンパイルの拒否)、`coverage` (対照のどちらも到達しない)、`inherited` (前回の保存) のいずれかで、実行を伴う判定はその変異を最初に判定した実行の形で表す。
形式は `tests/Mutation.Tests/verifying/StrykerReportFacts.cs` が固定する。
`reports/mutation-report.sarif` は SARIF 2.1.0 で、`SarifReport.cs` が書き出す。
生存と未被覆を `warning`、判定を確定できなかった変異を `note` の結果にし、位置は `PROJECTROOT` を基点にした相対 URI と 1 始まりの行と桁で表す。
形式は `tests/Mutation.Tests/verifying/SarifReportFacts.cs` が固定する。
`reports/timings.json` は `TimingsReport.cs` が書き出し、`phases`、`counters`、`targets`、`mutants` を持つ。
`phases` は build、mutate、compile、baseline、testing、total の段階別時間、`counters` は変異数、テスト数、score、worker の再起動回数、判定別件数、`targets` は対象別の内訳と中断、`mutants` は変異別の所要時間である。
変異別の記録が持つ実行数、所要時間、隔離の実行だったかは、`tests/Mutation.Tests/verifying/TestingOrchestratorTimingFacts.cs` が固定する。
`mutation-report.json` と `timings.json` は、走行が全変異の判定を確定したかを `RunStateReport.cs` が組み立てる `run` に書く。
`state` は `MutationRunResult.State` で、全件が確定していれば `completed`、取り消しで止まっていれば `interrupted`、取り消し以外の失敗で判定に至らなかった対象があれば `failed`、判定を確定できなかった変異が残れば `unjudged` である(この順に優先する)。
判定に至らなかった対象は `run.failedTargets`(取り消しで止まった対象は `run.interruptedTargets`)に名前を残し、変異の未判定がなくても `complete` は偽である。
`run.failureReasons` は対象の名前ごとに、`PipelineFailure` の種類の名前と詳細を `<種類>: <詳細>` で持つ。
変異を一件も持たない対象は、`TargetResult.Empty` が決める `EmptyReason` の名前とともに `run.emptyTargets` に書き、console 要約は「変異なし」か「build せず」と理由を出す。
0 件は検出の成功を示さないので、build した対象にも理由のない 0 件を残さない。
判定を確定できなかった変異は `MutantVerdict.Unjudged` で表し、報告の status は `Pending`、`statusReason` に理由を書く。
build が拒否した変異 (`MutantVerdict.CompileError`) の `statusReason` には、拒否した診断を書く。
検出にも未検出にも数えないので score の母数に入らず、`changed-lines` の判定は、未検出がなく未判定が残るときに合格と言わず失敗として返す。
形式は `tests/Mutation.Tests/verifying/RunStateReportFacts.cs` が固定する。
`--since` の実行では、`run.selection` が対象ごとに、選んだ範囲、理由、未分析の関係を持つ。
`StrykerReport.Parse` は、`run.selection[].unanalysed` を読み戻した報告の `Unanalysed` に取り出す。
`changed-lines` は未検出の有無を先に判定し、次に変更行の `Pending`、最後に走行の失敗・中断を判定する。
未検出があれば終了コード 2、未検出がなくても `Pending` または `failed`・`interrupted` の走行なら終了コード 1 であり、生成 0 件を成功の根拠にしない。
未分析の範囲は、正常な判定でもこれらの失敗の診断でも表示する。
`run` を持たない旧形式の報告は従来どおり判定し、未知の state は読取失敗にする。

`changed-lines` command は、`run --since` が書いた報告を、`infrastructure/git/ChangedLinesFromGit.cs` が返す変更行と突き合わせ、変わった行に重なる未検出の mutant を判定する。
`Survived` と `NoCoverage` を未検出と数える。
所在は `application/usecases/judge-changed-lines/JudgeChangedLines.cs` で、`tests/Mutation.Tests/root/ChangedLinesGateFacts.cs` と `verifying/JudgeChangedLinesFacts.cs` が固定する。
差分は `git diff --no-renames` の一回の解決で得て、移動と改名を削除と追加とみなす。
`--since` の file 選別と `changed-lines` の判定は、同じ解決を使う。
所在は `infrastructure/git/` である。

## 構造と依存方向

`src/` は四つの project からなる。

| project | 役割 |
|---|---|
| `src/Mutation/` | engine。単一の変異検査 context と組立点 |
| `src/Mutation.Cli/` | CLI。`composition/BuildCore.cs` が返す application の入口を呼ぶ入力変換と表示 |
| `src/Mutation.Worker/` | 常駐するテストホスト。基盤ごとのホストと、変異 assembly の切替を持つ |
| `src/Mutation.CompilerProbe/` | compiler の検査器。対象の build が使った Roslyn を読み込む別の process で、単体のソースの編集を検査して出力する |

engine は、変異の生成から判定・保存までを一つの操作として扱う単一 context である。
生成と判定は独立した業務ではなく、同じ変異と判定の規則を使う段階なので、別 context や業務型を置く shared kernel に分けない。
`domain/`、`application/`、`infrastructure/` の層に分かれ、依存は infrastructure から application、application から domain へ向かう。
`application/usecases/run-mutation-testing/` の `RunMutationTesting` が一回の操作を所有し、準備・生成・判定は同じ use-case 内の処理である。
`RunRequest` はその公開入力であり、`ReuseEnabled` が検出行列の指定時の再利用を止める。
`MutationSource` は準備ごとに生成入力を保持した `PreparedTarget` を返し、同じ project を後から準備しても、先の対象の入力を上書きしない。
保存した報告の変更行判定は `application/usecases/judge-changed-lines/` の別の公開操作である。
`composition/BuildCore.Create` は依存を組み立て、二つの application 入口を `MutationApi` として返すだけで、入力変換や業務判断を持たない。
`infrastructure/workers/protocol/` は worker 通信の契約であり、domain の共有型ではない。

依存方向と層の構成は `tests/Mutation.Tests/root/ArchitectureFacts.cs` が検査する。
検査の内容は次のとおりである。

- core が一つの context の層だけを持つ。
- domain が application、infrastructure、composition、通信契約を参照しない。
- application が infrastructure、composition、通信契約を参照しない。
- infrastructure が composition を参照しない。
- protocol が core の業務型や層へ依存しない。
- CLI が infrastructure へ届かない。
- domain と application の直下が規範の単位フォルダだけで構成され、project の root 直下が entry point だけである。

参照は Roslyn の意味モデルで解決し、コメントや文字列中の型名を依存として数えない。

engine の `Result` と閉じた直和は、隣接 checkout の typemodeling-dotnet を `src/Mutation/Mutation.csproj` の `ProjectReference` で参照する。
その analyzer は、root の `Directory.Build.props` が取り込む `TypeModeling.Analysis.props` で全 project に付ける。
取り込みが届かない project が solution にあれば、`Directory.Solution.targets` が solution の build を失敗させる。

テストの配置は次のとおりである。

| 場所 | 内容 |
|---|---|
| `tests/Mutation.Tests/` | ユニットテストと構造検査 |
| `tests/Mutation.ScriptedWorker/` | 台本どおりに応える worker。共有 worker と隔離 process の応答を決め、応答の前に待たせることも、応えないことも、init に失敗することも、応答の後に出力を書くこともできる。`TestingOrchestrator` の各検査と `BaselineExecutionFacts.cs` が使う |
| `tests/Mutation.TestNames/` | テストメソッドの名前の CA1707 だけを抑止する suppressor。`tests/Mutation.Tests/` が analyzer として読む |
| `tests/e2e/medium/` | 判定カテゴリ、三つのテスト基盤、変更行の判定、検出行列、SIGTERM と SIGKILL で止めた走行を実 process で検証する fixture と script |
| `tests/performance/` | 合成対象と実 project への測定 script |

## 保守の注意

- 注入クラスの正本は `MutantSwitchSource.Template` である。
  変えたら、worker の `SwitchAccessor` の束縛を揃える。
- xunit v2 の message sink は `SynchronousMessageReporting` を有効にして、被覆の drain の順序を保証している。
  所在は `src/Mutation.Worker/xunit/XunitTestHost.cs` である。
- Linux の binlog では csc 実行 file の絶対 path が `/` で始まるため、csc 引数の option 判定は `BinlogCompilations.IsOptionLike` に集約している。
- `TestingOrchestrator.ExecuteAsync` は呼び出しごとに独立した集計を返し、survivor の再検証の合成は `OrchestrationResult.Overlaid` が行う。
