using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の単位を走らせる順</summary>
/// <remarks>
/// 変異は通る単位を順にたどり、最初の失敗で確定する。短い単位を先に走らせると、多くの変異が長い単位の前に確定する
/// 元のテストに決まった順はなく、選んだ順で全テストが成功した対照だけを根拠にするので、並びを変えても証明の根拠は変わらない
/// </remarks>
public static class WalkOrder
{
    /// <summary>テストを単位にまとめ、所要時間の合計の短い順に並べる</summary>
    /// <param name="request">走らせるテストと所要時間</param>
    /// <param name="key">一意識別子から、テストの属する単位の名前への対応</param>
    /// <returns>走らせる順の単位。所要時間が同じか不在なら、要求での最初の出現の順。単位の中は要求の順</returns>
    public static IReadOnlyList<IReadOnlyList<string>> Arrange(WorkerRequest.SerialControl request, Func<string, string> key) =>
        [.. request.TestIds
            .Select((id, position) => (Id: id, Ms: request.CostsMs?[position] ?? 0))
            .GroupBy(test => key(test.Id), StringComparer.Ordinal)
            .OrderBy(unit => unit.Sum(test => test.Ms))
            .Select(unit => (IReadOnlyList<string>)[.. unit.Select(test => test.Id)])];
}
