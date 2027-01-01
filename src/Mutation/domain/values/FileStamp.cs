namespace Mutation.Domain;

/// <summary>内容を読まずに分かる file か link の状態</summary>
/// <remarks>
/// 内容を書き換えた後に更新日時を戻しても状態の変更日時を戻すことは不可能
/// 長さと更新日時だけの一致は同じ内容であることの根拠として不採用
/// </remarks>
/// <param name="Length">長さ(file も link も無ければ -1)</param>
/// <param name="Modified">更新日時</param>
/// <param name="Changed">inode の状態の変更日時(求められない OS では更新日時と同じ)</param>
/// <param name="Inode">inode の番号(求められない OS では 0)</param>
/// <param name="LinkTarget">link をたどらずに求めたときの link の指す先(link でなければ不在)</param>
public sealed record FileStamp(
    long Length,
    DateTime Modified,
    DateTime Changed,
    ulong Inode,
    string? LinkTarget
)
{
    /// <summary>file も link も無い状態</summary>
    public static FileStamp Missing { get; } = new(-1, default, default, 0, null);
}
