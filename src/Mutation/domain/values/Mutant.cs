namespace Mutation.Domain;

/// <summary>変異一件の静的な記述</summary>
/// <param name="Id">schemata の活性判定に使う連番</param>
/// <param name="OperatorName">変異を生成した演算子の名前</param>
/// <param name="FilePath">変異元ファイルの絶対 path</param>
/// <param name="Span">変異元のソース上の範囲</param>
/// <param name="Original">変異前のコード断片</param>
/// <param name="Replacement">変異後のコード断片</param>
/// <param name="InStaticContext">static 初期化文脈にあり process 単位の分離が要るか</param>
public sealed record Mutant(
    MutantId Id,
    string OperatorName,
    string FilePath,
    SourceSpan Span,
    string Original,
    string Replacement,
    bool InStaticContext
)
{
    /// <summary>
    /// 単体の source 編集として再現する変異の鍵
    /// source 編集で表せない変異では鍵が不在
    /// 鍵を持たない保存から復元した変異でも不在
    /// </summary>
    /// <remarks>
    /// schemata の連番と違い同じ文書への同じ byte 列の変更を指すのは同じ鍵
    /// `mutation reference --mutant` が受け取る鍵
    /// </remarks>
    public string? ReferenceKey { get; init; }

    /// <summary>
    /// 単体ソースで再現できる編集
    /// 表示用の断片と違い挿入テキストを切り詰めない編集
    /// </summary>
    public SourcePatch? SourceEdit { get; init; }

    /// <summary>編集の対象と照合した文書の元のバイト列の SHA-256</summary>
    public string? SourceDocumentSha256 { get; init; }
}
