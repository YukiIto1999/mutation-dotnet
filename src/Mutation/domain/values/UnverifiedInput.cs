namespace Mutation.Domain;

/// <summary>内容を確かめられず、入力の同一性を示せなくした入力</summary>
/// <param name="Path">確かめられなかった file か directory か project の path</param>
/// <param name="Reason">確かめられなかった理由</param>
public sealed record UnverifiedInput(string Path, string Reason)
{
    /// <summary>利用者が直す対象を探せる、path と理由の一行</summary>
    public override string ToString() => $"{Path} ({Reason})";
}
