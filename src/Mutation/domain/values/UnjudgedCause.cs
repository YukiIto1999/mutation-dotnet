using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>判定を確定できなかった理由</summary>
[Closed]
public abstract record UnjudgedCause
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private UnjudgedCause() { }

    /// <summary>走行が止まるまでこの変異の実行に取りかからなかった場合</summary>
    public sealed record NotRun : UnjudgedCause;

    /// <summary>この変異を実行している途中で走行が止まりその結果を採らなかった場合</summary>
    public sealed record Interrupted : UnjudgedCause;

    /// <summary>期限を超えたが変異のない対照の実行も終わらず競合による遅れと区別できなかった場合</summary>
    /// <param name="LimitMs">対照の実行が終わるのを待った長さ</param>
    public sealed record ContendedTimeout(double LimitMs) : UnjudgedCause;

    /// <summary>
    /// テストを走らせる worker が失敗の応答を返したか開けなかったか応えなかったために変異の判定を確かめられなかった場合
    /// 変異がテストに検出された事実のない状態
    /// </summary>
    /// <param name="Detail">
    /// 失敗の説明
    /// worker が返した理由か応答がなかった状況の記述
    /// </param>
    public sealed record RunnerFailure(string Detail) : UnjudgedCause;

    /// <summary>同じ対象を検査した複数のテスト suite のうち判定に至らなかった suite がありどの suite も検出していないので suite をまたいだ判定を確定できなかった場合</summary>
    /// <param name="Suites">この変異の判定に至らなかったテスト suite の名前</param>
    public sealed record SuitesIncomplete(IReadOnlyList<string> Suites) : UnjudgedCause;

    /// <summary>全名簿を逆の順に並べた新規 process で同じ変異を判定し直したときの検出と未検出の食い違い</summary>
    /// <param name="First">最初の判定の状態名</param>
    /// <param name="Second">判定し直した結果の状態名</param>
    public sealed record Unstable(string First, string Second) : UnjudgedCause;

    /// <summary>判定の途中で走行が前提にした入力の内容が置き換わりどの内容に対する結果か分からなくなった場合</summary>
    /// <param name="Paths">内容が置き換わったか読めなくなった file の絶対 path</param>
    public sealed record InputsChanged(IReadOnlyList<string> Paths) : UnjudgedCause;
}
