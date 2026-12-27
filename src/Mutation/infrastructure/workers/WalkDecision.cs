using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>証明付き共有実行の一歩から導く、変異の扱い</summary>
[Closed]
public abstract record WalkDecision
{
    /// <summary>列挙した派生以外の扱いを塞ぐ基底の構築</summary>
    private WalkDecision() { }

    /// <summary>元の実行と同じ事前状態で被覆する単位のテストが失敗した検出</summary>
    /// <param name="TestId">最初に失敗したテストの一意識別子</param>
    public sealed record Killed(string TestId) : WalkDecision;

    /// <summary>全ての被覆テストが事前状態から成功し、状態も事前に戻った生存</summary>
    public sealed record Survived : WalkDecision;

    /// <summary>残りの被覆テストを待つ途中</summary>
    public sealed record Pending : WalkDecision;

    /// <summary>証明できず新規 process での全件検査に回す</summary>
    /// <param name="Reason">証明できなかった理由</param>
    public sealed record Isolate(string Reason) : WalkDecision;
}
