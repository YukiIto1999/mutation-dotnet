# 制約

この文書は、利用者と保守者が結果の読み方を誤らないように、現在の実装に残る制約を示す。
README の制約に加えて、source から確かめられるものを置く。
各項目は対応する source の所在を持ち、制約を解消する変更と同じ変更で取り除く。
実測していない項目と、source の読取りから導いた推論の項目は、その旨を文中に示す。
以下の path は、特記がなければ `src/` からの相対である。

## 対象の特定

- `--solution` は `dotnet sln list` の C# project を `dotnet restore` の後に一件ずつ MSBuild で評価し、`IsTestProject` か `IsTestingPlatformApplication` が true の project をテスト project とする。
  テスト project が直接参照する solution 内の非テスト project だけを変異させ、間接参照や solution の外の project は対象にしない。
  test SDK を使わずに独自の仕組みでテストを走らせる project はテスト project と見なさない。
  評価は指定した `--configuration` で、project が並べる TFM ごとに行う。
  `--framework` を指定した走行は、テスト project が持つ TFM だけをその TFM での参照で検査し、指定のどれも持たないテスト project があれば build の前に失敗する。
  所在は `Mutation/infrastructure/msbuild/SolutionTargets.cs` と `ProjectQuery.cs` である。
- 複数の TFM があるテスト project では `--framework` で対象を指定する。
  `TargetSelection` はテスト側が実際に参照した成果物から SUT の compile を選び、テスト assembly の配置には MSBuild の `TargetPath` を使う。
  Unix では成果物のパスの大小文字を区別する。
  参照パスと一致しない別の DLL は、名前が同じでも検査対象にならない。
  コンパイルは指定した TFM に絞るが、restore は SDK の依存関係に従うため、未選択の TFM が要求するパッケージや SDK がなくて失敗することがある。
  `-p:TargetFramework` を依存 project まで一律に渡すと、異なる TFM 向けの参照用 assets を壊すため、この方法では restore を絞らない。
- `run` はテストに配備した対象 DLL と、変異元のコンパイラが出力した実装 DLL の内容を照合する。
  ビルド後に別実装へ差し替わっている場合や、どちらかを読めない場合は、その対象の判定を出さない。
  配備処理を含めて一件の編集を検査するには `reference` を使う。
  照合箇所は `Mutation/infrastructure/msbuild/TargetLocation.cs` である。
- 走行の間に置き換わった入力は `Mutation/infrastructure/fingerprint/InputWatch.cs` が見つけるが、次の置き換わりは見つけない。
  走行自身の build の間のもの(捕捉は build の後に始まる)、`deps.json` が挙げない配備先のファイル(設定、テストデータ)、配備先の外にあってテストが読むファイル、二回の照合の間に元の内容へ戻ったもの。
  statx を使えない環境(Linux 以外と古い libc)では、長さを変えずに書き換えて更新日時を戻したものも見つけない。
  最後の場合を除き、置き換えた後の内容で動いたテストの結果が判定に混ざり得る。
  走行を他の作業から切り離すには、作業コピーを分けて走らせる。
- 単体ソースの再実行では、ビルドしたテストの評価から起動方式と `TargetPath` を読む。
  MTP ではその DLL を直接起動するが、VSTest の `dotnet test --no-build` はテスト project を改めて評価するため、実行時にも同じ DLL を選ぶ project 設定が必要である。
  所在は `Mutation/infrastructure/reference/ReferenceBuilds.cs` と `NativeTestRuns.cs` である。
- source generator の再実行では、実際の csc 呼び出しに記録された analyzer config を読み、build property、ソースごとの `.editorconfig`、追加ファイルの metadata を渡す。
  別のディレクトリにある依存 DLL も、csc の analyzer 参照に含まれていれば、generator より後に指定されていても読み込める。
  generator が時刻などコンパイル外の状態を読む場合まで、元と同じ生成結果になる保証はない。
  所在は `Mutation/infrastructure/roslyn/GeneratorExecution.cs` と `GeneratorOptions.cs` である。
- 切替 DLL に載せる前に、`Mutation/infrastructure/roslyn/SourceAdmission.cs` が単体編集に対象プロジェクトのコンパイラ設定・analyzer・診断抑止器を適用する。
  元版は compiler の Error だけを調べ、解決できない型か member があれば全ての候補を通常 SDK で検査する。
  元版に analyzer が Error を出す食い違いは、その範囲の編集だけを通常 SDK に回す。
  `EditedGeneratorInputs.cs` は、編集後の生成ソースのパス・構文解析設定・内容を切替 DLL の元の生成ソースと照合する。
  出力が違う場合、診断が残る場合、拡張を読み込めない場合は、通常 SDK で再検査し、その場では `CompileError` にしない。
  独自の MSBuild target や実ファイルを直接読む拡張まで再現するものではない。
  それらが結論を左右する場合は、`reference` で実ファイルの編集を検証する。
  編集ごとの検査は範囲を絞る。
  実効の重大度が Error になり得ない診断だけを持つ analyzer は走らせず (`TreatWarningsAsErrors` などで analyzer の例外 AD0001 が Error になる設定では全 analyzer を走らせる)、残りを編集した member か文書の範囲で走らせる。
  symbol の動作を持つ analyzer は、型の symbol の動作が別の member や別の partial 宣言に報告し得るので、編集を含む最も外側の型の全ての宣言 (別の文書の partial 宣言を含む) の範囲で走らせる。
  symbol の動作は自身の symbol の宣言だけを読んで報告することが前提である。
  編集の位置は、編集後の文書が記録した元の text からの置き換えで決める。
  構文木どうしの照合は再解析の cache の状態で結果が変わり、同じ編集の範囲が走行ごとに変わるので使わない。
  compilation 終了か symbol 終了の動作を持つ analyzer と、未使用の field・event・primary constructor の引数の compiler の警告は、識別子を消す編集でだけ compilation 全体で調べる。
  値だけを変える編集がこれらの診断を新たに生む場合は見逃す。
  member の中に閉じた編集は、member ごとに一つずつ選んだ編集を一つの compilation にまとめ、各 member の範囲の診断で振り分ける (`SourceAdmissionBatch.cs`)。
  member の本体の束縛は他の member の本体に依存しないことが前提で、範囲の外の診断が出た編集は一件ずつ調べ直す。
  文書範囲の analyzer を持つ対象と、抑止器で外し得る Error を元から含む文書では、一つの compilation に一文書一編集とし、その文書に analyzer と抑止器をかける。
  symbol の動作を持つ analyzer がある対象では、一つの compilation に最も外側の型ごとに一編集とし、その型の全ての宣言に analyzer をかける (`SourceAdmissionType.cs`)。
  識別子を消す編集の compilation 全体の検査は、範囲の検査を通った編集のうち置き換えの範囲が重ならないものを一つの compilation にまとめる (`SourceAdmissionWide.cs`)。
  診断は編集の属する型と参照を減らした宣言の型で編集へ帰属させ、帰属した編集を分けて調べ直し、一件で残る診断をその編集の拒否とする。
  参照を減らすだけの編集を重ねても、単独の編集で出る全体の診断は消えないことが前提である。
  generator の出力は、それまでの検査で拒否しなかった編集ごとに照合する。
  警告から昇格した Error の抑止は、抑止器の判断が診断のある文書だけで決まるとみなし、編集した文書で抑止器をかけ直す。
  範囲の決め方は `AdmissionReach.cs`、`EditScope.cs`、`CompilerSuppression.cs` にある。
- MTP と、`.runtimeconfig.json` を配備する xUnit v2・VSTest では、そのファイルで worker の CLR、共有フレームワーク、`AppContext` 設定を選ぶ。
  CLI は `net10.0`、worker は `net8.0` でビルドし、CLI は .NET 10 が無い機ではより新しいメジャーの runtime で動く (`RollForward=Major`)。
  非 MTP の DLL に設定ファイルがない場合だけ worker 自身の設定を使う。
  Linux では xUnit v2 の .NET 8 テストを、その CLR 上で同じ単体編集の通常実行と照合した。
  MTP の in-process server には `Assembly.SetEntryAssembly` が必要で、この API がない CLR や self-contained 配備を別の CLR で代行して成功扱いにはしない。
- Linux の `strict` では `MUTATION_MTP_BWRAP` に `bwrap` の絶対パスを指定すると、元版・不活性・活性の全 worker がテストの `.deps.json` を使う。
  自分のマウント名前空間の中だけで対象 DLL をテストの配備先に読み取り専用で重ねるため、テストが CLR の `TRUSTED_PLATFORM_ASSEMBLIES` を列挙しても、本来のパスからその走行の DLL を読める。
  テストの発見も同じマウントでテスト実行体を起動する。
  プロジェクトの配備物は上書きしないが、テストが書き込む他のファイルや外部サービスは隔離しない。
  Linux の user namespace と bind mount の利用が前提であり、失敗時に別の配備物で判定を続けない。
  マウントを使う worker は、CLI の終了まで生存する一つの専用スレッドから起動する。
  Linux の [parent-death signal](https://man7.org/linux/man-pages/man2/PR_SET_PDEATHSIG.2const.html) は起動元のスレッドに結び付くため、通常の thread pool に起動を任せると CLI が生きていても worker が強制終了され得る。
  テストを実行するのは専用スレッドでなく、従来どおり別プロセスである。
- この指定がない場合や `review` では worker 自身の `.deps.json` を使う。
  テストの依存は、読み込みの時点でテストの `.deps.json` から解決する(package の `runtimes/<rid>` の native と managed の資産を含む)。
  テストが読む `AppContext` の `TRUSTED_PLATFORM_ASSEMBLIES`、`APP_CONTEXT_DEPS_FILES`、`APP_CONTEXT_BASE_DIRECTORY` は、読み込みの前にテストの配置を指す値へ書き換える。
  ただし対象 DLL の path は、テストの出力ではなくその走行が読み込む DLL の置き場を指す。
  起動引数は `Mutation/infrastructure/workers/WorkerProcessStart.cs` で決める。
- 判定する変異を一件も生成しなかった対象では、baseline のテストを実行しない。
  テストが元の状態で成功することも確かめないので、その対象のテストの失敗は報告に現れない。
  所在は `Mutation/application/usecases/run-mutation-testing/TargetRun.cs` の `MutateAndTestAsync` である。

## テストの実行

- 既定の `strict` は、xUnit v2、VSTest adapter (NUnit、MSTest)、MTP では証明付き共有実行を使う。
  全テストを単位ごとに直列に流した不活性対照の順を一つの worker でたどり、変異を通る単位を元の実行と同じ事前状態から走らせ、成功後は状態が事前に戻ったことを確かめる。
  単位は、fixture か class の範囲の hook を共有する test class か collection の全テストで、共有するものがなければテスト一件である。
  fixture の instance を class で共有する NUnit では常に test class になる。
  短い method は、状態の照合の時間を分け合うため、test class の中で合計 100 ms まで一つの単位に束ねる。
  利用者が順を宣言したテスト (xUnit の orderer、NUnit の Order、MSTest の DependsOn、TUnit の Order を指定した NotInParallel と ParallelGroup) は、宣言の範囲を一つの単位にまとめ、基盤の決める順で走らせる。
  assembly 全体に順を宣言すれば全テストが一単位になり、共有実行の利点は無くなる。
  直列の対照は、collection、test class、method のテストを続けて走らせたまま、所要時間の短いものから走らせ、その順で失敗するテストがあれば名簿の順で採り直す。
  証明できない変異は、変異ごとに新しい worker で全テストを要求する。
  プロセス外のファイル、サービス、時計や乱数は隔離しない。
  - 宣言していない順に頼るテスト (同じ単位でない前のテストが残した状態を使うもの) は、単位を並べ替えた直列の対照で失敗すれば名簿の順で採り直す。
    並べ替えた順でも偶然成功すれば、変異の下で単位を単独で走らせた失敗を検出とみなしうる。
    順の宣言は属性の完全名で見分け、独自の orderer の基盤の拡張や runsettings の指定 (MSTest の `OrderTestsByNameInClass` など) は見分けない。
  - 証明付き共有実行の事前状態の一致は、static field から辿れる状態、環境変数などの大域設定、テスト assembly の directory と worker 専用の一時 directory の一覧で確かめる。
    directory を指す link は指す先の path だけを見て、中へは入らない。
    generic 型の static field は、変異 assembly とテスト assembly の metadata に閉じた型として現れるものを照合する。
  - 指紋に見えないのは、ほかの directory のファイル、外部サービス、unmanaged の状態、`[ThreadStatic]` の field、generic の文脈の中か反映だけで閉じる型の static field である。
    これらを介した汚染は、変異を活性化しない実行の失敗で見つける。
    変異を走らせた後に別の単位が変異なしで失敗すれば、同じ worker で確かめた生存を取り下げ、新規 process の全件検査に回す。
    検出のあった単位は最後に変異なしでもう一度走らせ、失敗すれば、その単位で走らせた変異を全て新規 process に回す。
  - 指紋に見えない状態の変化が、変異なしのどの実行も失敗させず、変異を活性化したときの後のテストだけを失敗させる場合は見逃す。
    汚染した worker を、別の変異が残した見える変化のために先に捨てた場合も見逃す。
  - static field から辿れる object が 200 万を超える対象では、照合のたびに対象とテストの状態が変わったとみなすので、生存は全て新規 process で確かめる。
  - worker を作り直したときは、変異なしの実行で状態を変えないと確かめた単位を走らせずに続ける。
    指紋に見えない状態を残す単位を省いた場合は、後の単位の変異なしの実行の失敗で見つけ、以後は省かない。
    変異なしのどの実行も失敗しなければ見逃す。
  - 新規 process に回した変異は、通るテストを含む単位のうち短いものを先に走らせ、失敗を変異なしの同じ列の成功で裏付ければ、残りを走らせずに検出とする。
    `mutation-report.json` の `killedBy` は、その列で最初に失敗したテストになる。
  - 状態の指紋を採ると、対象とテストの assembly、変異 assembly が使い得る library の static 初期化子が元の実行より早く走る。
    初期化子が他のテストの書き換える状態を読む場合は、元の実行と結果が変わり得る。
  - テスト assembly だけが使う第三者の library (assertion や mock の library、テスト基盤) の状態は照合しない。
  - 変異 assembly が使い得る第三者の library の状態は、cache や object pool の中身と区別できない。
    変異なしでも library の状態が変わる単位から後の失敗と生存は、どちらも新規 process で確かめる。
    失敗した単位があれば、その単位を先に試す。
  - 変異なしの実行で一度でも変わった library の static field は、その後に変異が書き換えても worker を作り直さない。
    変異が書き換えた後の実行で変わったものは数えない。
    書き換えた値が後の変異の検出を作る場合は、その単位の変異なしの実行も失敗しなければ見逃す。
  - `deps.json` が project として載せない assembly (assembly の file を直接参照する自作の library など) は第三者の library とみなす。
  - 単位の外の fixture や hook を共有するテストが通る変異は、単位ごとの実行で fixture や hook を作り直すので証明に使わず、全名簿の隔離で検査する。
    対象は NUnit の SetUpFixture の名前空間の下、MSTest の AssemblyInitialize か AssemblyCleanup、xUnit v3 の AssemblyFixture、TUnit の assembly・test session の範囲の hook か通知の受け手がある全テストと、class をまたいで共有する ClassDataSource (data source の object が持つものを含む) か DependsOn を宣言する class である。
    TUnit の assembly と test session の context とほかのテストの一覧、xUnit v3 の `ITestContext.KeyValueStorage` を得る呼び出しがあれば、全テストが単位の外を共有するとみなす。
    TUnit と MSTest の hook と、これらの呼び出しは、テスト assembly と並べて配置した library のものも読む。
    判別は属性と interface の完全名で行い、同じ働きをする独自の仕組みは見逃す。
    xUnit v2 の拡張が加える assembly の範囲の fixture も判別しない。
    並列でしか成功しないテストがあると直列の対照がどちらの順でも失敗し、その対象では全名簿の隔離に戻る。
  - TUnit の単位は `--maximum-parallel-tests 1` を付けた session で直列に走らせる。
    test class を引けないテストは一件ずつの session で走らせ、証明には使わない。
  - TUnit は data source の列挙を process で一度だけ行うので、worker はどのテストにも当たらない UID を要求した session で基盤を整えてから状態の指紋を採る。
    直列の対照で `TestContext.Current` の外に到達した変異は証明に使わない。
    `[Before(Class)]` などテストの開始前か終了後の hook の中の到達は、`TestContext.Current` が最初のテストを指していても持ち主の無い到達として数える。
    テストの実行文脈を引き継いだ別の task がテストの終了後も走り続けると、その到達は終わったテストのものとして数えない (持ち主無し) が、終了の記録より前に走った分は終わったテストのものとして数える。
  - VSTest adapter の結果の directory は worker 専用の directory に向け、状態の指紋では見ない。
    テストがその directory に書いた file は照合しない。
  - 並列の一括対照と直列の対照のどちらでも通らなかった変異は、走らせずに `NoCoverage` にする。
  所在は `Mutation/infrastructure/workers/CertifiedWalk.cs`、`WalkLedger.cs`、`Mutation.Worker/walking/` である。
  `--mode review` は共有 worker と被覆による選択を許す。
  変異に到達しなかった検出・生存は新規 process で確かめ直すが、到達していても以前の static 状態により判定が変わることはある。
  `--validate-survivors` は `review` 専用で、共有 worker で生存した変異を、新規 process で元版の成功テスト全件にかけ直す。
  変異を直接通らないテストも、別のテストが残した値を通じて検出する場合がある。
  再検証は同時に一変異だけとする。
  共有 worker での検出や、実行前の未被覆判定を再検証する指定ではない。
  `strict` の生存は証明付き共有実行か新規 process の全件実行で確かめるので受け付けない。
- `--concurrency` は `review` の変異の同時実行数の上限で、テストコレクション数の指定ではない。
  `strict` は、同じファイル・ポートなどを複数の変異が取り合わないよう一度に一変異のテストだけを実行する。
  ただし lane が一つのときは、次の変異の新規 process を前の変異の実行中に起動し、テストの発見まで済ませておく。
  発見で理論テストのデータを列挙する場合は、そのコードが前の変異のテストと同時に走る。
  `--strict-concurrency N` は、テストがプロセスの外の資源を共有しないと利用者が表明したときに strict の同時検査を N 本にする指定で、engine はこの表明を確かめない。
  別のプログラムが同じ資源を書き換えることや、一つのテストが次の実行に残す外部状態までは防げない。
  隔離プロセスは `review` の `--concurrency`、`strict` の `--strict-concurrency` の lane ごとに一つと、次の変異のために先に起動する一つの、合わせて最大で lane 数より一つ多く同時に走り、メモリが足りなければさらに起動を待つ。
  同時実行を許すかは `Mutation/application/usecases/run-mutation-testing/VerifyMutants.cs` が決め、メモリによる入場制限は `Mutation/infrastructure/workers/MemoryAdmission.cs` が行う。
  Linux で空きが worker の数だけ足りなければ、`--concurrency` と `--strict-concurrency` の指定より少ない数で走る。
- xUnit v2 の全件実行では、配備したテスト assembly のコレクション並列設定を使う。
  ただし、テスト別の被覆を取得する実行、証明付き共有実行、ヒット数に上限を設けた変異は直列で走る。
  VSTest adapter の設定はこの変更の対象ではない。
- Microsoft.Testing.Platform では元の成果物の対照と strict の不活性対照が全 UID を一括実行する。
  review の不活性対照では、対応する TUnit の選別前の名簿を元の名簿と照合し、通常テストを同じ session で走らせる。
  非同期実行中の UID に被覆を帰属させ、所有 UID が不明な到達は特定のテストに絞らない。
  非同期文脈を取得できない版では UID ごとに session を開く。
  strict の一括対照では、到達しても UID に帰属できない被覆を `coveredBy: []` と報告しない。
  所在は `Mutation.Worker/platform/PlatformTestHostBaseline.cs` と `Mutation/infrastructure/workers/BaselineExecution.cs` である。
- TUnit 1.53.0 / 1.76.0 の strict では、元 DLL の名簿を独立に採る。
  不活性対照と全件を要求した変異では、テストの選別前の名簿を同じ実行内で照合する。
  全件行列は全 UID の完了を要求し、通常検査は失敗 UID の通知を受けて初めて打ち切る。
  照合できない版では従来どおり発見を別に行う。
- TUnit の `[Explicit]` のテスト（test method に付いたものと、基底から継承したものを含めて test class に付いたもの）は、通常の `dotnet test` と同じく名簿に入れず、対照でも変異の検査でも走らせない。
  明示テストだけが検出する変異は `Survived` になる。
  テストがすべて明示テストなら、テストが見つからないものとして失敗する。
  明示テストは、発見の node の位置（`location.type` と `location.method`）から test class と method を引いて見分ける。
  位置を引けないテストは通常のテストとして扱う。
  選別前の名簿を照合できる版では、TUnit 自身の判別と食い違えば、その実行を名簿の不一致として失敗にする。
  所在は `Mutation.Worker/platform/TUnitExplicit.cs` と `TUnitRoster.cs` である。
- 対応する TUnit で `strict --detection-matrix` の全件隔離実行が最終応答の前に止まると、`mutation-report.json` は、名簿を照合した後に受理できた成功・失敗を変異ごとの `interruptedMatrixRuns` に残す。
  `passedTestIds` と `failedTestIds` は `testFiles` の ID を参照する。
  失敗を載せるには、その実行で変異への到達を確認できている必要がある。
  `runId` は隔離実行一回の識別子で、再試行は別の項目になる。
  ある項目にない UID の結果は不明であり、別の試行の結果で穴を埋めてはならない。
  途中で失敗を観測しても、それだけで `Timeout` が `Killed` に変わったり `killedBy` に加わったりはしない。
  全 UID の途中結果がそろっても、行列の完成には最終応答が必要である。
- 最初の失敗での打ち切りは、xunit v2 では sink、Microsoft.Testing.Platform では失敗した UID の通知後に送る取消要求を使う。
  取消が間に合う前に複数の結果が届く場合がある。
  VSTest adapter は `Cancel` を使わないので、残りの被覆テストを走らせ切る。
  所在は `Mutation.Worker/platform/PlatformSession.cs` と `Mutation.Worker/vstest/VstestTestHost.cs` である。
- Microsoft.Testing.Platform の変異実行は、検出行列でも一つの run に要求した UID をまとめて渡す。
  review のテスト別の被覆観測では、共有 fixture の寿命がこの実行と異なり得る。
- VSTest adapter ホストは実行のたびに executor を作り直すので、共有ホストの利点は xunit v2 と Microsoft.Testing.Platform より小さい見込みである。
  現在の値は測定していない。
- probe を通らないループと、hit limit の例外を握り潰す包括的な catch は、probe の上限で捕らえられない。
  実行時間の予算に応答の猶予を足した期限と、worker の終了で捕らえる。
- 変異の下のテストに課す常駐メモリの上限は、250 ms ごとの測定で見張る。
  測定の間に確保した分は上限を超えるので、厳密な割り当ての上限ではない。
  機の空きが上限より少なければ、上限に達する前に kernel が process を止めることがある。
  測定の間に起動して終わった子孫と、終わった子孫が最後の測定より後に確保した分は数えない。
  fork の後に exec していない子は、親の最大を超えた分だけを数える。
  常駐メモリを `/proc` から測るので、Linux 以外では上限がなく、際限なく確保する変異は期限か機の側の制限で止まる。
  機が process を強制終了した場合は、worker の異常終了として確かめる。
  所在は `Mutation/infrastructure/processes/HostSampling.cs`、`HostMemory.cs` と `Mutation/domain/services/MemoryJudgement.cs` である。
- 到達と被覆のビットは thread 間で同期する。
  終了を待たずにテストが残した background task は、次のテストの観測区間に入ることがある。
  review の被覆だけで、このようなテストの独立性は証明できない。
- worker への各指示には応答の期限があり、期限を超えるか取り消しの要求を受けると worker process を終了する。
  実行全体を包む期限は持たず、外側の期限は SIGTERM などの信号で与える。
  SDK build の途中では、起動した build の隔離範囲 (Linux では専用のプロセスグループ、他の OS ではプロセスツリー) を終了して中断を報告する。
  候補列挙と単体編集の診断は取消要求を確認する。
  すでに始まった一括 emit が即座に停止することは保証しない。
  所在は `Mutation/infrastructure/msbuild/BinlogBuilds.cs`、`Mutation/infrastructure/workers/WorkerClient.cs` と `Mutation/application/usecases/run-mutation-testing/TargetRun.cs` である。
- worker が応答を返さず終了した変異は、変異のない対照の実行が全テストを成功させ、変異の下でテスト列を半分ずつ走らせて落とすテストを一件に絞れた場合だけ検出に数え、それ以外は未判定にする。
  二つ以上のテストが揃って初めて落ちる変異と、落ちたり落ちなかったりする変異は、変異が原因でも未判定になる。
  絞る間に環境の障害で落ちた場合は、検出と区別できない。
  期限切れだけは、競合による遅れと区別して未判定にする。
  変異のない対照の所要時間から作り直した予算で再実行し、それも期限を超えた場合に限って、期限切れを検出に数える。
  常駐メモリの上限を超えた変異も同じ手順で確かめる。
  対照の実行の後に機がさらに遅くなり、再実行だけが期限を超えた場合は、検出と区別できない。
  対照の実行が、変異の予算の 5 倍と 5 分の長い方までに終わらない機では、未判定のまま残る。
  所在は `Mutation/infrastructure/workers/RunEvidence.cs`、`VerdictInterpretation.cs`、`TimeoutAdjudication.cs`、`CrashAdjudication.cs` と `Mutation/domain/aggregates/run-result/TargetResult.cs` である。
- `--exclude-static` が外す変異は、static 初期化でしか実行されない変異より広い。
  構文上 static の文脈にある変異は、通常の被覆テストがあっても外す。
  所在は `Mutation/domain/services/MutantScheduler.cs` の `Plan` である。

## 判定と継承

- 一括 emit に失敗しても、そのことだけでは `CompileError` にしない。
  `SourceFallback` は候補を一件ずつソースに適用する。
  まず元の build の csc と同じ Roslyn を読み込んだ検査器が、記録された引数の compilation に編集を当てて source generator をかけ直し、csc と同じ analyzer と抑止器と診断の重さで抑止されない Error が出たものを、作業領域も build も作らずに `CompileError` にする。
  検査器が受け入れた候補は、編集で変わる assembly を利用側も含めて検査器が全て書ければ、それを配備済みのテスト出力へ差し替えてテストし、書けない候補と検査器を使えない候補は、利用側を含む通常のビルドで確かめる。
  検査器は csc と同じ analyzer と抑止器を走らせるが、Error を探す範囲は候補の振り分けと同じく編集の及ぶ範囲に絞る (compilation の終わりと symbol の終わりの診断、未使用の宣言の警告は識別子を消す編集で compilation 全体を調べる)。
  analyzer が実行ごとに異なる診断を出す場合や、範囲の外の文書の analyzer の診断を編集が変える場合は、通常のビルドと結果が変わり得る。
  source generator が csc の process と検査器の process で異なる source を生成する場合 (環境変数や時刻に依存する場合など) は、通常のビルドと結果が変わり得る。
  所在は `Mutation/infrastructure/reference/CompilerProbes.cs` と `src/Mutation.CompilerProbe/` である。
  compiler の検査器は、csc より前に対象のソースの内容を読む MSBuild の処理がないことを前提にする。
  binlog の target の実行の記録がソースの file 名に触れていれば検査器に任せないが、評価時の property 関数など、記録に file 名を残さずにソースを読む処理は見逃す。
  また analyzer や generator が実行ごとに異なる診断を出す場合は、通常のビルドと結果が変わり得る。
  所在は `Mutation/infrastructure/reference/CompilerSites.cs` である。
  配備済みのテスト出力の assembly の差し替えは、csc の後に obj の assembly の path を記録に残さずに書き換える処理 (評価時の property 関数や、引数に path を持たない独自の task) を見逃す。
  所在は `Mutation/infrastructure/reference/AssemblyRewrites.cs` である。
  差し替えの間は、配備済みのテスト出力の隣に `<出力の名前>.mutation-<識別子>-<番号>` の写しと `.lock` の file を置く。
  隣に書けない配備、出力の directory の名前に依るテストがある対象と、`--strict-concurrency` の数だけ同時に走らせると失敗するテストがある対象では差し替えず、増分 build で判定する。
  走行を強制終了するか、テストの残した process が写しに書き続けていると写しが残り、同じテスト出力を差し替える次の走行が、`.lock` に書かれた名前のものだけを消す。
  所在は `Mutation/application/usecases/run-mutation-testing/SwapLanes.cs` である。
  利用側も作り直す編集では、csc 以外の task が対象や利用側の assembly から作る file (serializer の事前生成や、assembly を読む code の生成など) は元のまま残る。
  csc の記録が無い利用側は、テストの project から `ProjectReference` を辿るか、配備済みの assembly の metadata の参照から見つける。
  対象の assembly を `Reference` で直接参照し、対象の定数を写しただけで metadata に参照を残さない F# や VB の project は見つけられず、元の assembly のままテストする。
  所在は `Mutation/infrastructure/reference/ProbeSetups.cs` と `Mutation.CompilerProbe/probing/ProbeDeployment.cs` である。
  検査器は csc が generator の生成した text の checksum の算法を `/checksumalgorithm` で上書きする設定を、Roslyn の内部の設定 `GeneratorDriverOptions.ChecksumAlgorithm` で倣う。
  読み込んだ Roslyn がこの設定の名前を変えると、generator の生成した text を持つ対象では元の出力を再現できず、単体の source の候補はすべて増分 build に回る。
  所在は `Mutation.CompilerProbe/probing/ProbeSessionOpen.cs` である。
  `--exclude-test-trait` を指定した走行の増分 build は、除かなかった元のテストを識別子で選んで走らせる。
  変異が識別子を変えるか行を減らせば `Pending` にし、変異が増やした行は走らせないので、その行だけが検出する変異を見逃す。
  差し替えで判定する変異は trait で選び直すので当たらない。
  単体ソースの元版のビルドとテストは、`strict` でも対象ごとに一度だけ行い、候補の間で共有する。
  作業コピーや再現キーの照合に失敗した場合と、ランナーの失敗をテストに帰属できない場合は `Pending` になる。
  現行の `unjudgedBy.runnerFailure` はテスト起動前の失敗も含むため、ランナーの障害件数として集計せず `statusReason` の段階と理由を確認する。
- 変異の build の失敗を一度の記録だけで `CompileError` にする根拠は、binlog の task、位置、元の build の csc 引数に限る。
  error の code では区別しないので、`TreatWarningsAsErrors` などの方針で error にした analyzer の診断は、CS で始まらなくても数える。
  CS で始まっても source に位置の無い診断は数えない。
  一つでも帰属できない error が混ざれば、方針による拒否が同じ build にあっても記録だけでは決めない。
  `#line` で別の path へ写した位置や、csc に渡していない file の位置も帰属できない。
  帰属できない失敗と期限の超過は、無変異の build と変異の build をもう一度ずつ行って確かめる。
  無変異が通り変異がまた失敗すれば `CompileError`、変異が通ればその build のテストから判定し、無変異も失敗すれば `Pending` にする。
  この確かめは build を二回増やす。
  変異の build が終わらない場合は、期限をもう一度待つ。
  csc の引数は path と文字列の一致だけを照合し、同じ path の参照・analyzer・生成 source の内容が元の build と同じことは確かめない。
  所在は `Mutation/infrastructure/reference/ReferenceCompilerErrors.cs` である。
- Git の無視対象を作業領域に複写しない。
  `IgnoredInputs` は、元の隔離ビルドで MSBuild が評価した生成先、プロジェクトのディレクトリの `bin`・`obj`・`TestResults`、道具の出力先の中にある無視対象だけを、宣言なしで省く。
  これらは clean と clone で失われる場所なので、中のファイルが再生成されるかは確かめない。
  生成先に手で置いたファイルをテストが読む場合は、写しではそのファイルが無いものとして判定する。
  プロジェクトのファイルが無いディレクトリの `bin` は、`obj/project.assets.json` が残っていなければ生成先と認めない。
  評価したプロジェクトを含むディレクトリは、評価値が生成先でも認めない。
  道具の出力先にある追跡していないファイルは、無視対象でなくても写さない。
  走行中に道具が書き換えるためである。
  出力先がプロジェクトを含むときは区別できないので写す。
  `--omit-ignored` で宣言した glob に自身か祖先が合う無視対象は、理由を問わずに省く。
  宣言はビルドとテストがそのパスを読まないという利用者の申告であり、engine は確かめない。
  宣言に合わない無視された directory は、glob の wildcard より前の区画がその中を名指すか、wildcard を含む glob の固定の区画がそれを含むときだけ中身を一件ずつ照合する。
  `**/bin` は全ての directory に届くので、拒否の診断は directory の中の最初のパスを示す。
  診断は拒む無視対象を 10 件まで並べる。
  所在は `Mutation/infrastructure/reference/IgnoredInputs.cs` である。
- 作業領域に、root の外の祖先 directory にある build の設定を写さない。
  `Directory.Build.props`、`Directory.Packages.props`、`global.json`、`nuget.config`、`.editorconfig` などを、元の build と作業領域の build の片方だけが祖先から読む配置では、`roots` の失敗として判定を拒む。
  `reference` なら `--root` で広げた root の中の設定は写る。
  走行の root は project を含む Git の作業木の root に決まるので、必要な設定を作業木の中へ移す。
  root の直下の設定で探索が終わるものは、外側に何があっても比べない。
  最も近い一つだけを読む設定と、`root = true` を宣言した `.editorconfig` がこれに当たるので、別の作業木の中に置いた作業木や clone もそのまま判定できる。
  root の直下の MSBuild の設定が上へ探す関数か自分と同じ file 名を含むときは、外側を取り込み得るとみなして比べる。
  別の名前の file を介した取り込みと、root の外を直接指す import は見つけない。
  所在は `Mutation/infrastructure/reference/AncestorInputs.cs` である。
- `--with-baseline` の再利用は、入力の閉包の同一性が前回と一致するときだけ許す。
  全体の再構築は、閉包の同一性に、対象のソースごとの変わった行の範囲と `--since` が選んだ候補の範囲を加えた指紋を照合する。
  変異ごとの継承は、閉包の同一性、変異列、判定の経路、判定を決めるテストの集合を照合する。
  単体の source で得た判定には、テストと参照先の project の project file、ソース、compile の入力と引数も加えた同一性の一致を求める。
  閉包は、csc 引数、ソース、additional file、embed する file、analyzer config、参照する assembly、analyzer と generator、resource、署名の鍵、test 出力の file、dotnet host と worker の配備 directory、engine・compiler の assembly、runtime と OS の版、環境変数、作業 directory、構造化した設定である。
  file は内容、環境変数は名前と値を hash に含める。
  `INVOCATION_ID`、`SSH_CONNECTION`、`TMUX_PANE`、`SHLVL` など、起動した session、端末、shell の一回分だけを名指す環境変数は、テストにも build にも渡さず、同一性にも含めない。
  全ての名前は `Mutation/infrastructure/dotnet/ChildEnvironment.cs` にある。
  それ以外の環境変数が起動ごとに変わる環境では、毎回継承できない。
  `env -u <名前>` で除いて起動する。
  確かめられない入力が一つでもあれば同一性を示せないので、何も継承せず、全体の再構築も再開もしない。
  その入力の path と理由を表示する。
  test 出力の directory にテストが残した socket、名前付き pipe、指す先の無い link は、内容を持たないものとして種類か指す先だけを含め、継承を妨げない。
  種類を調べられるのは Linux だけで、他の OS では socket を確かめられない入力として扱う。
  同一性を持たない前の版の保存は、継承の根拠にしない。
  所在は `Mutation/infrastructure/fingerprint/CompilationFingerprint.cs`、`InputClosure.cs` と `Mutation/infrastructure/snapshot/SnapshotReuse.cs` である。
- `strict` の `--with-baseline` は、継承した判定の 1 割を実行し直して照合するが、残りの 9 割は照合しない。
  標本は織り込みと単体の source を区別せずに選ぶので、単体の source の変異が少なければ標本に入らないことがある。
  閉包の外の状態 (時刻、外部の file やサービス) に判定が左右されるテストでは、標本が一致しても継承した判定が今回の結果と食い違うことがある。
- `--recheck` は、変異を事前に活性化した新規 process でテストの順を逆にして判定し直し、判定が揺れた変異を未判定にする。
  揺れが二回の実行で現れなければ見逃す。
  xUnit v2 のように runner が独自の順で走らせる場合、逆順の要求は順を変えず、新規 process で全件を走らせる違いだけが残る。
- 閉包に入れない入力がある。
  テスト assembly の directory と csc の引数が指す file の外にある file、network、時刻、SDK の props と targets のうち csc の引数と bin の内容に現れないものである。
  テスト側の source と compiler 引数は、単体の source で得た判定だけに照合する。
  変異 assembly で得た判定には、実行する assembly と runtime asset の内容を照合するので、同じ実行成果物になる source だけの変更では無効化しない。
  `--with-baseline` は、これらの外部状態から判定が独立しているテストに限って使う。
  実行時に必要な file は MSBuild の `CopyToOutputDirectory` などで test 出力に含め、外部状態を読むテストでは `--with-baseline` を付けず毎回判定する。
  worker が選ぶ共有 runtime の全 file や roll-forward による選択結果は別途捕捉しないので、再利用する間は installed runtime を固定する。
  `TestResults` の名による除外は行わず、engine が所有する作業 directory だけを除外する。
  その directory がテスト assembly を含む場合や、dotnet host の実体を絶対 path で特定できない場合は同一性を作らず、再利用しない。
- テスト assembly の directory は、対象の assembly の複製も含めて hash する。
  deterministic でない compile は、build のたびに内容が変わり、同一性が一致しないので再利用できない。
  再検査は強制されるので判定は壊れないが、再利用の利点を失う。
  `tests/e2e/medium/reuse/verify-reuse.sh` の fixture では、同じ入力の再利用と、設定を変えた後の同じ入力の再利用を実行して確かめている。
- 継承を求めない走行も、次回のために入力の同一性を求めて判定を保存する。
  参照 assembly とテスト出力の内容を読む I/O が、走行ごとに対象の数だけかかる。
  生成する変異を絞る指定(`--mutate`、`--operators`、`--ignore-operators`、`--ignore-methods`)と `--since` の有無は保存の置き場を分けるので、切り替えても互いの保存を失わない。
  それ以外の設定(`--mode`、`--exclude-static`、`--validate-survivors`、`--since` の基点、`--changed-lines`、絶対 path に解決した `--omit-ignored` の glob など)は、列の要素境界を保った JSON として閉包に入る。
  これらを切り替えた走行は、同じ置き場の保存を継承せず上書きする。
  設定ごとに残すには `--output` を分ける。
  `--validate-survivors` を求めなかった走行の `Survived` を、求めた走行が継承することはない。
  `--checkpoint` と `--resume` の走行は試行ごとの置き場に保存するので、`--with-baseline` の継承元にならない。
- 今回の観測だけで決まる分類は、継承した判定より常に優先する。
  織り込みの拒否、到達を観測した対照から決まる `NoCoverage`、`Ignored` である。
  継承が届くのは、今回の実行計画に載った変異と、単体の source で判定する変異だけである。
  所在は `Mutation/application/usecases/run-mutation-testing/TargetRunInherit.cs` である。
- 判定の確定ごとの追記の記録は、`--validate-survivors` の再検証の結果と `--detection-matrix` の行列の行を持たない。
  `--detection-matrix` の実行は継承を使わないので、止まった行列の実行を続きから実行することはできない。
  所在は `Mutation/infrastructure/snapshot/SnapshotJournal.cs` と `Mutation/application/usecases/run-mutation-testing/RunRequest.cs` である。

## 変更による選別

- `--since` は、変わったファイルを対象とテストと参照する project の build graph に照らして分類し、対象へ届く変更があれば対象の production の全範囲を候補にする。
  変えたソースの未変更の呼び出し元と、変えたテストが検出する production は、file より細かく選べないので、これらの関係では全範囲が最小である。
  `--changed-lines` はこの広げ方を行わず、届く関係を未分析として報告に残す。
  所在は `Mutation/domain/services/ChangeImpact.cs` である。
- project 参照は、MSBuild の評価に記録された `ProjectReference` item を推移的に辿る。
  評価後の target が追加した参照など、評価に現れない関係は project 参照として分類できない。
  ただし、関係が不明な file の変更を影響なしにはせず、対象全体へ広げる。
  所在は `Mutation/infrastructure/msbuild/TargetGraphs.cs` である。
- 走行のたびに、テストが依存する全 project の C# compile をやり直す。
  restore、参照の解決、複写は増分のまま残る。
  `CoreCompile` の出力に `$(NonExistentFile)` を含めない独自の compile target は、増分判定で省かれると csc の記録が残らず、その project が対象かテストなら走行は失敗し、参照先なら入力の不明な project として扱う。
  分類と変異生成の対象は選択した TFM の compilation に限られる。
- project の外にある import や fixture は、compiler 入力に直接現れない場合がある。
  名前や配置で「入力ではない」と推測せず、関係不明の変更を全範囲へ広げる。
  このため文書だけの変更でも全範囲を分析しうる。
  `bin` と `obj` の下の file は、既知の compiler 入力なら先にその関係を採り、それ以外の build 成果物だけを除外する。
- 消えたファイルの変更前の参照は追わず、build 成果物以外の削除は、場所や拡張子によらず全範囲を選ぶ。
- build の前に対象を外す判定は、`--since` に `--changed-lines` を併せた走行と `--mutate` を指定した走行に限る。
  `--changed-lines` も `--mutate` も無い `--since` の走行は、既知の入力に無い file の変更も関係不明として全対象へ広げるので、build の前には外せず、全対象を build する。
  判定は production の project の MSBuild の評価が示す `Compile` item で行い、build しない。
  build の途中で target が足す `Compile` item（source generator の出力や、独自の target が足す file）は見えない。
  `--changed-lines` では、project の置き場の下の `.cs` も変更として拾うので、置き場の下に足される file は外す根拠にならない。
  置き場の外の file を build の途中でだけ足す project では、その file の変更だけの走行で対象を外し、変異を作らない。
  `--mutate` では、評価に現れず build の途中でだけ足す file が glob に入っても、評価した `Compile` item がどれも glob に入らなければ対象を外す。
  所在は `Mutation/domain/services/BuildScope.cs` と `Mutation/infrastructure/msbuild/ProjectEvaluations.cs` である。
- build から外した対象の `run.selection` は、対象とテストの project の評価した `Compile` item だけから作る。
  参照する project の入力と、binlog から読む build 入力は build しないと読めない。
  そのため参照する project の source の変更は `dependency-changed` でなく `unknown-input` として `unanalysed` に残る。
  対象かテストの project の置き場かその祖先に置いた慣例の名前と拡張子の build 設定（`Directory.Build.props` など）だけを `config-changed` とし、それ以外の build 入力の変更は `unknown-input` になる。
- build から外した対象は判定の保存を読みも書きもしないので、前回の `--with-baseline` の判定は次に build する走行まで残る。
  `--checkpoint` の入力の照合には、外した理由と変わった file の並びを対象の同一性として使う。
- 外さなかった対象では、候補が空でも build は実行する。
  baseline のテストは、判定する変異が無ければ実行しない。
- 分類の結果は、報告の `run.selection` と console 要約に残る。
  `changed-lines` が出力する未分析の記述は、報告の `run.selection[].unanalysed` を読むので、この項を持たない前の版の報告では出力しない。
