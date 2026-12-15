using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>判定を確定できなかった理由</summary>
[Closed]
public abstract record UnjudgedCause
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private UnjudgedCause()
    {
    }

    /// <summary>走行が止まるまで、この変異の実行に取りかからなかった</summary>
    public sealed record NotRun : UnjudgedCause;

    /// <summary>この変異を実行している途中で走行が止まり、その結果を採らなかった</summary>
    public sealed record Interrupted : UnjudgedCause;

    /// <summary>期限を超えたが、変異のない対照の実行も予算に収まらず、競合による遅れと区別できなかった</summary>
    /// <param name="ControlMs">対照の実行の所要時間。応答がなければ不在</param>
    /// <param name="BudgetMs">変異一件の実行時間予算</param>
    public sealed record ContendedTimeout(double? ControlMs, double BudgetMs) : UnjudgedCause;

    /// <summary>テストを走らせる worker が失敗の応答を返したか、開けなかったか、応えなかったために、変異の判定を確かめられなかった。変異がテストに検出された事実はない</summary>
    /// <param name="Detail">失敗の説明。worker が返した理由か、応答がなかった状況の記述</param>
    public sealed record RunnerFailure(string Detail) : UnjudgedCause;

    /// <summary>同じ対象を検査した複数のテスト suite のうち判定に至らなかった suite があり、どの suite も検出していないので、suite をまたいだ判定を確定できなかった</summary>
    /// <param name="Suites">この変異の判定に至らなかったテスト suite の名前</param>
    public sealed record SuitesIncomplete(IReadOnlyList<string> Suites) : UnjudgedCause;

    /// <summary>同じ変異を、全名簿を逆の順に並べた新規 process で判定し直すと、検出と未検出が食い違った</summary>
    /// <param name="First">最初の判定の状態名</param>
    /// <param name="Second">判定し直した結果の状態名</param>
    public sealed record Unstable(string First, string Second) : UnjudgedCause;
}
