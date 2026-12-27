using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>順をたどる走行の進み具合の見積もりと通知</summary>
/// <remarks>
/// 一つの位置の仕事を、単位の基準の所要時間に、不活性の実行とその単位を通る変異の数を掛けて見積もる
/// 前の位置で検出の決まった変異は後の位置で走らないので、進みは見積もりより早いことがある
/// 判定は長い単位で滞るので、判定の件数だけでは止まっているのか進んでいるのかが分からない
/// </remarks>
/// <param name="basis">直列の対照の観測</param>
/// <param name="progress">進行を伝える通知先</param>
internal sealed class WalkMeter(WalkBasis basis, Action<RunProgress> progress)
{
    /// <summary>進みの百分率を伝える間引き</summary>
    private readonly ProgressCadence cadence = new(100, TimeProvider.System);

    /// <summary>進みの更新の排他</summary>
    private readonly Lock gate = new();

    /// <summary>たどる worker ごとの、終えた仕事の見積もり</summary>
    private readonly List<double> done = [];

    /// <summary>全ての worker の仕事の見積もりの和</summary>
    private double total;

    /// <summary>一つの worker がたどる計画の仕事の追加。全ての worker の分を、たどり始める前に加える</summary>
    /// <param name="plans">その worker が受け持つ計画</param>
    /// <returns>位置と、その位置で終えた実行の数の受け取り先。たどり終えれば、位置に単位の数を受け取る</returns>
    internal Action<int, int> Add(IReadOnlyList<MutantPlan> plans)
    {
        var walker = done.Count;
        done.Add(0);
        var position = basis
            .Units.SelectMany((unit, index) => unit.Select(test => (test, index)))
            .ToDictionary(pair => pair.test, pair => pair.index);
        var runs = new int[basis.Units.Count];
        Array.Fill(runs, 1);
        foreach (
            var at in plans.SelectMany(plan =>
                ((MutantExecution.Certified)plan.Execution)
                    .Observers.Select(observer => position[observer])
                    .Distinct()
            )
        )
        {
            runs[at]++;
        }

        double[] cost = [.. runs.Select((_, at) => basis.CostMs(at))];
        var before = new double[runs.Length + 1];
        for (var i = 0; i < runs.Length; i++)
        {
            before[i + 1] = before[i] + (cost[i] * runs[i]);
        }

        total += before[^1];
        return (at, ran) =>
            Advance(
                walker,
                at == cost.Length
                    ? before[at]
                    : Math.Min(before[at] + (cost[at] * ran), before[at + 1])
            );
    }

    /// <summary>一つの worker の進みの更新と、間引いた通知</summary>
    private void Advance(int walker, double finished)
    {
        lock (gate)
        {
            done[walker] = Math.Max(done[walker], finished);
            var percent = total > 0 ? (int)(done.Sum() / total * 100) : 0;
            if (cadence.Due(percent))
            {
                progress(new RunProgress.WalkAdvanced(percent));
            }
        }
    }
}
