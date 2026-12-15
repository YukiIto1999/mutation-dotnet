using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>証明付き共有実行の一歩から導く、変異の扱い</summary>
[Closed]
public abstract record WalkDecision
{
    /// <summary>列挙した派生以外の扱いを塞ぐ基底の構築</summary>
    private WalkDecision()
    {
    }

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

/// <summary>証明付き共有実行の進み具合と、変異ごとの判定の決め方</summary>
/// <remarks>
/// 直列の対照の単位の順の位置ごとに、その単位のテストが通る未決の変異を持つ
/// 検出は事前状態が元の実行と同じことだけで決まり、生存は被覆する全単位の成功と状態の復帰で決まる
/// </remarks>
public sealed class WalkLedger
{
    /// <summary>位置ごとの、そのテストが通る変異の計画</summary>
    private readonly Dictionary<int, List<MutantPlan>> byPosition = [];

    /// <summary>変異ごとの、まだ成功を確かめていない被覆テストの位置</summary>
    private readonly Dictionary<MutantId, HashSet<int>> remaining = [];

    /// <summary>変異ごとの、走らせた時間とテストの数</summary>
    private readonly Dictionary<MutantId, (double ElapsedMs, int Executed)> effort = [];

    /// <summary>扱いを決めた変異</summary>
    private readonly HashSet<MutantId> decided = [];

    /// <summary>証明付きで検査する計画と、たどる順からの台帳の構築</summary>
    /// <param name="plans">証明付きの実行形を持つ計画</param>
    /// <param name="units">直列の対照で単位を走らせた順</param>
    public WalkLedger(IReadOnlyList<MutantPlan> plans, IReadOnlyList<IReadOnlyList<TestIndex>> units)
    {
        var position = units.SelectMany((unit, index) => unit.Select(test => (test, index))).ToDictionary(pair => pair.test, pair => pair.index);
        foreach (var plan in plans)
        {
            var positions = ((MutantExecution.Certified)plan.Execution).Observers.Select(observer => position[observer]).ToHashSet();
            remaining[plan.MutantId] = positions;
            effort[plan.MutantId] = (0, 0);
            foreach (var at in positions)
            {
                if (!byPosition.TryGetValue(at, out var list))
                {
                    list = [];
                    byPosition[at] = list;
                }

                list.Add(plan);
            }
        }
    }

    /// <summary>この位置のテストが通り、この位置でまだ成功を確かめていない未決の変異の計画</summary>
    /// <param name="position">たどる順の位置</param>
    /// <returns>未決の計画</returns>
    public IReadOnlyList<MutantPlan> Pending(int position) =>
        byPosition.TryGetValue(position, out var plans)
            ? plans.Where(plan => !decided.Contains(plan.MutantId) && remaining[plan.MutantId].Contains(position)).ToArray()
            : [];

    /// <summary>扱いの決まっていない全ての計画</summary>
    /// <returns>未決の計画</returns>
    public IReadOnlyList<MutantPlan> Undecided() =>
        byPosition.Values.SelectMany(plans => plans).Where(plan => !decided.Contains(plan.MutantId)).DistinctBy(plan => plan.MutantId).ToArray();

    /// <summary>走らせた時間とテストの数</summary>
    /// <param name="mutant">変異の連番</param>
    /// <returns>この変異の一歩の所要時間の和と走らせた被覆テストの数</returns>
    public (double ElapsedMs, int Executed) Effort(MutantId mutant) => effort[mutant];

    /// <summary>証明できない変異を新規 process での検査に回す</summary>
    /// <param name="mutant">変異の連番</param>
    /// <param name="reason">証明できなかった理由</param>
    /// <returns>新規 process に回す扱い</returns>
    public WalkDecision Isolate(MutantId mutant, string reason)
    {
        decided.Add(mutant);
        return new WalkDecision.Isolate(reason);
    }

    /// <summary>被覆する一つの単位を変異を活性化して走らせた一歩からの扱い</summary>
    /// <param name="mutant">変異の連番</param>
    /// <param name="position">走らせた単位のたどる順の位置</param>
    /// <param name="testIds">走らせた単位のテストの一意識別子</param>
    /// <param name="step">worker が返した一歩の結果</param>
    /// <returns>決まった扱い。残りの被覆する単位を待つなら途中</returns>
    public WalkDecision Observe(MutantId mutant, int position, IReadOnlyList<string> testIds, WorkerResponse.Stepped step)
    {
        var (elapsed, executed) = effort[mutant];
        effort[mutant] = (elapsed + step.Ms, executed + testIds.Count);
        var left = remaining[mutant];
        var decision = step.Outcome switch
        {
            WorkerContract.OutcomeKilled when step.FailedTestIds.Count > 0 && step.FailedTestIds.All(id => testIds.Contains(id, StringComparer.Ordinal)) =>
                new WalkDecision.Killed(step.FailedTestIds[0]),
            WorkerContract.OutcomeKilled => new WalkDecision.Isolate("the failed test lies outside the step's unit"),
            WorkerContract.OutcomeHitLimit => new WalkDecision.Isolate("the probe budget was exhausted"),
            WorkerContract.OutcomeSurvived when step.Reached != true => new WalkDecision.Isolate("the covering unit did not reach the mutant"),
            WorkerContract.OutcomeSurvived when step.Changes.Count > 0 => new WalkDecision.Isolate("the mutant left the process state changed"),
            WorkerContract.OutcomeSurvived => left.Remove(position) && left.Count == 0 ? new WalkDecision.Survived() : new WalkDecision.Pending(),
            _ => (WalkDecision)new WalkDecision.Isolate($"the worker reported an unknown outcome '{step.Outcome}'"),
        };
        if (decision is not WalkDecision.Pending)
        {
            decided.Add(mutant);
        }

        return decision;
    }
}
