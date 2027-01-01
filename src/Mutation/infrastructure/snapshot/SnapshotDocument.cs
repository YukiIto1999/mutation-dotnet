namespace Mutation.Infrastructure.Snapshot;

/// <summary>継承元となる一回分の実行の保存形</summary>
/// <remarks>file の内容を同一性が含むので file ごとの hash を別に持たない保存形</remarks>
/// <param name="CompilationFingerprint">変異の生成入力の全体の指紋</param>
/// <param name="Tests">
/// 連番順の全テストの素性
/// 元のテストの観測の名簿に単体の source の実行が足したテストが続く並び
/// </param>
/// <param name="Files">ファイルの絶対 path から連番順の変異の素性と判定への対応</param>
/// <param name="ClosureIdentity">
/// 判定を決める入力の閉包の同一性
/// 判定を確定できなかった変異が残る保存にもこの項が存在
/// この項を持たない前の版の保存は継承の根拠から除外
/// </param>
/// <param name="ReplayIdentity">
/// 閉包にテストと参照先の project の入力を加えた同一性
/// 単体の source で判定した変異の継承はこの同一性も一致するときだけ
/// 入力を全て確かめられなかった保存は不在
/// </param>
/// <param name="SchemaVersion">
/// 保存の書式と判定の意味の版
/// SnapshotStore.SchemaVersion と違う保存は再構築・継承・順序の手がかりのいずれの用途からも除外
/// この項を持たない前の版の保存は不在
/// </param>
/// <param name="BaselineTests">Tests の先頭から元のテストの観測が名簿に持つ件数</param>
/// <param name="RunIdentity">
/// 閉包のうち走行の全対象で共通の部分の同一性
/// 用途は継承できない理由を伝えるためだけ
/// </param>
public sealed record SnapshotDocument(
    string? CompilationFingerprint,
    IReadOnlyList<SnapshotTest> Tests,
    IReadOnlyDictionary<string, IReadOnlyList<SnapshotMutant>> Files,
    string? ClosureIdentity = null,
    string? ReplayIdentity = null,
    int? SchemaVersion = null,
    int BaselineTests = 0,
    string? RunIdentity = null
);

/// <summary>変異一件の素性と前回の判定</summary>
/// <param name="Operator">変異演算子の名前</param>
/// <param name="Line">変異元の 1 始まり行番号</param>
/// <param name="Column">変異元の 1 始まり桁番号</param>
/// <param name="EndLine">変異元終端の 1 始まり行番号</param>
/// <param name="EndColumn">変異元終端の 1 始まり桁番号</param>
/// <param name="Replacement">変異後のコード断片</param>
/// <param name="Status">前回の判定の状態名</param>
/// <param name="KilledBy">検出したテストの識別子(検出以外は不在)</param>
/// <param name="Original">変異前のコード断片</param>
/// <param name="InStaticContext">static 初期化文脈にあるか</param>
/// <param name="CoveringTests">
/// 被覆したテストの連番
/// Tests への添字(被覆を観測できなかった変異は不在)
/// </param>
/// <param name="ReferenceKey">同じ source 編集を単体で再現するための鍵(鍵のない変異は不在)</param>
/// <param name="KillerName">変異で増えた検出テストの表示名(元の名簿にあるテストと検出以外は不在)</param>
/// <param name="SourceReplayed">単体の source で判定したか</param>
/// <param name="Detail">compile の失敗の診断(それ以外の判定は不在)</param>
public sealed record SnapshotMutant(
    string Operator,
    int Line,
    int Column,
    int EndLine,
    int EndColumn,
    string Replacement,
    string Status,
    string? KilledBy,
    string Original,
    bool InStaticContext = false,
    IReadOnlyList<int>? CoveringTests = null,
    string? ReferenceKey = null,
    string? KillerName = null,
    bool SourceReplayed = false,
    string? Detail = null
);

/// <summary>保存した一テストの素性</summary>
/// <param name="Id">テストの一意識別子</param>
/// <param name="Name">テストの表示名</param>
/// <param name="Ms">実行の所要時間</param>
public sealed record SnapshotTest(string Id, string Name, double Ms);
