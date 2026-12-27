using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>テストの process が超えて止められた上限</summary>
[Closed]
public abstract record Overrun
{
    /// <summary>列挙した派生以外の上限を塞ぐ基底の構築</summary>
    private Overrun()
    {
    }

    /// <summary>実行時間の期限</summary>
    public sealed record Deadline : Overrun;

    /// <summary>process 木の常駐メモリの上限</summary>
    /// <param name="LimitBytes">超えた上限</param>
    public sealed record Memory(long LimitBytes) : Overrun;
}
