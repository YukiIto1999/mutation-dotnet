namespace Mutation.Domain;

/// <summary>基準経路が単体の source 編集として実行できる変異候補一件</summary>
/// <param name="Key">
/// 単体変異の鍵
/// source 編集で表せないか文書の識別がなければ不在
/// </param>
/// <param name="OperatorName">候補を生成した演算子の名前</param>
/// <param name="Document">対象 project の directory からの `/` 区切りの相対 path</param>
/// <param name="DocumentPath">build した作業領域での文書の絶対 path</param>
/// <param name="DocumentSha256">文書の byte 列の SHA-256(読めないか構文木と食い違えば不在)</param>
/// <param name="Span">報告上の位置(元の文書の 1 始まりの行と桁)</param>
/// <param name="Original">報告に載せる変異前のコード断片</param>
/// <param name="Replacement">報告に載せる変異後のコード断片(表示用で編集には不使用)</param>
/// <param name="SchemataExclusion">schemata が注入しない理由(注入するなら不在)</param>
/// <param name="Edit">元の文書へ当てる編集かその編集を表せなかった理由</param>
public sealed record ReferenceMutant(
    string? Key,
    string OperatorName,
    string Document,
    string DocumentPath,
    string? DocumentSha256,
    SourceSpan Span,
    string Original,
    string Replacement,
    string? SchemataExclusion,
    ReferenceEdit Edit
);

/// <summary>候補を単体の source 編集として表した結果</summary>
/// <param name="Patch">元の文書への最小の置換(表せなければ不在)</param>
/// <param name="Unrepresentable">表せなかった理由(表せれば不在)</param>
public sealed record ReferenceEdit(ReferencePatch? Patch, string? Unrepresentable);

/// <summary>元の文書への最小の置換</summary>
/// <param name="Start">元の文書での開始位置(UTF-16)</param>
/// <param name="Length">元の文書で置き換える長さ(UTF-16)</param>
/// <param name="Text">挿入する text</param>
/// <param name="Sha256">置換の位置と挿入 text の SHA-256</param>
/// <param name="OriginalSpan">元の文書で置き換える範囲の行と桁</param>
/// <param name="MutatedSpan">変異後の文書で挿入した text が占める範囲の行と桁</param>
public sealed record ReferencePatch(
    int Start,
    int Length,
    string Text,
    string Sha256,
    SourceSpan OriginalSpan,
    SourceSpan MutatedSpan
);
