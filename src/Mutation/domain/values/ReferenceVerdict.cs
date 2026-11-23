using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>基準経路での単体変異一件の判定</summary>
[Closed]
public abstract record ReferenceVerdict
{
    /// <summary>列挙した派生以外の判定を塞ぐ基底の構築</summary>
    private ReferenceVerdict()
    {
    }

    /// <summary>元の build で成功したテストが、変異の build で失敗した</summary>
    /// <param name="By">元で成功し変異で失敗したテスト</param>
    public sealed record Killed(IReadOnlyList<NativeTestResult> By) : ReferenceVerdict;

    /// <summary>元と同じテストの全てが変異でも成功し、終了も正常だった</summary>
    /// <param name="Passed">変異でも成功したテストの数</param>
    public sealed record Survived(int Passed) : ReferenceVerdict;

    /// <summary>元と同じ入力で成功した build が、変異を当てると失敗した</summary>
    /// <param name="Detail">build 出力の末尾</param>
    public sealed record CompileError(string Detail) : ReferenceVerdict;

    /// <summary>検出とも未検出とも確定できなかった</summary>
    /// <param name="Reason">理由の分類名</param>
    /// <param name="Detail">理由の説明</param>
    public sealed record Unjudged(string Reason, string Detail) : ReferenceVerdict;
}

/// <summary>基準経路の準備が続けられない想定内の失敗</summary>
/// <param name="Stage">失敗した段階の名前</param>
/// <param name="Detail">失敗の説明</param>
public sealed record ReferenceFailure(string Stage, string Detail);
