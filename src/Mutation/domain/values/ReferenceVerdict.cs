using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>基準経路での単体変異一件の判定</summary>
[Closed]
public abstract record ReferenceVerdict
{
    /// <summary>列挙した派生以外の判定を塞ぐ基底の構築</summary>
    private ReferenceVerdict() { }

    /// <summary>元の build のテストは全て成功し変異の build で実行したテストの一件以上が失敗したという判定</summary>
    /// <param name="By">
    /// 検出した一件以上のテスト
    /// 変異で失敗した元のテスト
    /// 変異で失敗した元のテストが無ければ変異で消えた最初の元のテスト
    /// 変異で消えた元のテストも無ければ変異で増えて失敗したテスト
    /// </param>
    public sealed record Killed(IReadOnlyList<NativeTestResult> By) : ReferenceVerdict;

    /// <summary>変異の下で実行したテストの全てが成功し終了も正常だったという判定</summary>
    /// <param name="Passed">変異の下で成功したテストの数</param>
    public sealed record Survived(int Passed) : ReferenceVerdict;

    /// <summary>元と同じ入力で成功した build が変異を当てると失敗したという判定</summary>
    /// <param name="Detail">build 出力の末尾</param>
    public sealed record CompileError(string Detail) : ReferenceVerdict;

    /// <summary>検出とも未検出とも確定できなかった判定</summary>
    /// <param name="Reason">理由の分類名</param>
    /// <param name="Detail">理由の説明</param>
    public sealed record Unjudged(string Reason, string Detail) : ReferenceVerdict;
}

/// <summary>基準経路の準備が続けられない想定内の失敗</summary>
/// <param name="Stage">失敗した段階の名前</param>
/// <param name="Detail">失敗の説明</param>
public sealed record ReferenceFailure(string Stage, string Detail);
