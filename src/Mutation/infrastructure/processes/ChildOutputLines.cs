namespace Mutation.Infrastructure.Processes;

/// <summary>子 process の出力から末尾の切り詰めと別に条件に合う行を全て集める記録</summary>
/// <remarks>csc は DiagnosticSuppressor の抑止を info 行で大量に出すので末尾だけでは前に出た error を失う問題</remarks>
/// <param name="keep">集める行の条件</param>
internal sealed class ChildOutputLines(Func<string, bool> keep)
{
    /// <summary>
    /// 集める行の数の上限
    /// 上限を超えたら全ての行を集められたとは言えない状態
    /// </summary>
    internal const int Limit = 10_000;

    /// <summary>集めた行</summary>
    private readonly List<string> lines = [];

    /// <summary>上限を超えたか</summary>
    private bool overflowed;

    /// <summary>出力の一行の受け取り(条件に合えば収集)</summary>
    /// <param name="line">出力の一行</param>
    public void Offer(string line)
    {
        if (!keep(line))
        {
            return;
        }

        lock (lines)
        {
            if (lines.Count < Limit)
            {
                lines.Add(line);
            }
            else
            {
                overflowed = true;
            }
        }
    }

    /// <summary>集めた全ての行(上限を超えていれば不在)</summary>
    /// <returns>出力順の行か不在</returns>
    public IReadOnlyList<string>? Complete()
    {
        lock (lines)
        {
            return overflowed ? null : [.. lines];
        }
    }
}
