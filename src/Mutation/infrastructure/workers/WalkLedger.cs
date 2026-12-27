using Mutation.Domain;
using Mutation.Protocol;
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

/// <summary>証明付き共有実行の進み具合と、変異ごとの判定の決め方</summary>
/// <remarks>
/// 直列の対照の単位の順の位置ごとに、その単位のテストが通る未決の変異を持つ
/// 検出は事前状態が元の実行と同じことだけで決まり、生存は被覆する全単位の成功と状態の復帰で決まる
/// 状態の指紋には見えない所がある。後に続く不活性の対照が失敗すれば、同じ worker で確かめた成功は状態が戻った証明を失うので取り下げる
/// 検出は、同じ単位の不活性の実行が直前と直後に成功したことで裏付けるので、後の対照の失敗では取り下げない
/// 不活性の実行でも対象とテストの状態が変わる位置は、一度走らせると事前状態に戻せないので、変異を走らせない位置として外す
/// 外した位置の後と、不活性の実行で第三者の library の状態が変わった位置から後では、変異を活性化した元の実行と違いうる状態から変異が走る
/// 一度だけ登録するための条件を変えた変異は、登録の済んだ状態から走ると、元の実行では起きない二重の登録で失敗する
/// そこでの検出も生存も確定せず、失敗した単位を新規 process で先に試す
/// </remarks>
public sealed class WalkLedger
{
    /// <summary>直列の対照の観測。単位を走らせた順を持つ</summary>
    private readonly WalkBasis basis;

    /// <summary>位置ごとの、そのテストが通る変異の計画</summary>
    private readonly Dictionary<int, List<MutantPlan>> byPosition = [];

    /// <summary>変異ごとの、まだ成功を確かめていない被覆テストの位置</summary>
    private readonly Dictionary<MutantId, HashSet<int>> remaining = [];

    /// <summary>変異ごとの、事前状態に戻せないので変異を走らせずに外した被覆テストの位置</summary>
    private readonly Dictionary<MutantId, HashSet<int>> barred = [];

    /// <summary>変異ごとの、走らせた時間とテストの数</summary>
    private readonly Dictionary<MutantId, (double ElapsedMs, int Executed)> effort = [];

    /// <summary>元の実行と違いうる状態から走るので、結果を確定できない変異と、その理由</summary>
    private readonly Dictionary<MutantId, string> doubts = [];

    /// <summary>元の実行と違いうる状態から走って失敗した変異と、失敗した単位の位置</summary>
    private readonly Dictionary<MutantId, int> suspects = [];

    /// <summary>扱いを決めた変異</summary>
    private readonly HashSet<MutantId> decided = [];

    /// <summary>今の位置で得た、対照を待つ扱い</summary>
    private readonly List<(MutantPlan Plan, WalkDecision Decision)> held = [];

    /// <summary>今の worker での成功と状態の復帰に扱いが基づく変異の計画</summary>
    private readonly Dictionary<MutantId, MutantPlan> resting = [];

    /// <summary>証明付きで検査する計画と、たどる順からの台帳の構築</summary>
    /// <param name="plans">証明付きの実行形を持つ計画</param>
    /// <param name="basis">直列の対照の観測</param>
    public WalkLedger(IReadOnlyList<MutantPlan> plans, WalkBasis basis)
    {
        this.basis = basis;
        var position = basis
            .Units.SelectMany((unit, index) => unit.Select(test => (test, index)))
            .ToDictionary(pair => pair.test, pair => pair.index);
        foreach (var plan in plans)
        {
            var positions = ((MutantExecution.Certified)plan.Execution)
                .Observers.Select(observer => position[observer])
                .ToHashSet();
            remaining[plan.MutantId] = positions;
            barred[plan.MutantId] = [];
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
            ? plans
                .Where(plan =>
                    !decided.Contains(plan.MutantId) && remaining[plan.MutantId].Contains(position)
                )
                .ToArray()
            : [];

    /// <summary>扱いの決まっていない全ての計画。対照を待つ扱いの計画は決まっていないものに含める</summary>
    /// <returns>未決の計画</returns>
    public IReadOnlyList<MutantPlan> Undecided() =>
        byPosition
            .Values.SelectMany(plans => plans)
            .Where(plan =>
                !decided.Contains(plan.MutantId)
                || held.Exists(entry => entry.Plan.MutantId == plan.MutantId)
            )
            .DistinctBy(plan => plan.MutantId)
            .ToArray();

    /// <summary>扱いを全て決め終え、今の worker でこの先を走らせても取り下げうる扱いがないか</summary>
    /// <remarks>生存は後に続く不活性の実行を対照に使うので、生存を確かめた worker では順の最後までたどる</remarks>
    public bool Finished =>
        decided.Count == remaining.Count && held.Count == 0 && resting.Count == 0;

    /// <summary>走らせた時間とテストの数</summary>
    /// <param name="mutant">変異の連番</param>
    /// <returns>この変異の一歩の所要時間の和と走らせた被覆テストの数</returns>
    public (double ElapsedMs, int Executed) Effort(MutantId mutant) => effort[mutant];

    /// <summary>新規 process での検査の実行形</summary>
    /// <remarks>たどる間に失敗した単位があれば、その単位だけを先に試す。なければ、変異を活性化してすでに成功した単位のテストを、検出しそうにないので先に試すテストから外す</remarks>
    /// <param name="plan">証明付きの実行形を持つ計画</param>
    /// <returns>新規 process での検査の実行形</returns>
    public MutantExecution.Isolated Fallback(MutantPlan plan)
    {
        var isolated = plan.Execution.ToIsolated();
        if (suspects.TryGetValue(plan.MutantId, out var failed))
        {
            return isolated with
            {
                Likely =
                    basis.Units.Count == 1
                        ? null
                        : MutantScheduler.Trial(basis.Units[failed], basis.CostMs(failed)),
            };
        }

        if (isolated.Likely is not { } likely)
        {
            return isolated;
        }

        var untried = remaining[plan.MutantId]
            .Concat(barred[plan.MutantId])
            .SelectMany(position => basis.Units[position])
            .ToHashSet();
        TestIndex[] order = [.. likely.TestOrder.Where(untried.Contains)];
        return isolated with
        {
            Likely = order.Length == 0 ? null : likely with { TestOrder = order },
        };
    }

    /// <summary>今の位置で得た扱いに検出があり、単位を不活性でもう一度走らせて確かめる必要があるか</summary>
    /// <remarks>単位が見えない状態を通して繰り返しに耐えなければ、変異を活性化した二度目の実行の失敗は変異の検出ではない</remarks>
    public bool NeedsControl => held.Exists(entry => entry.Decision is WalkDecision.Killed);

    /// <summary>今の位置の扱いの確定</summary>
    /// <returns>確定した計画と扱い</returns>
    public IReadOnlyList<(MutantPlan Plan, WalkDecision Decision)> Confirm()
    {
        var confirmed = held.ToArray();
        held.Clear();
        return confirmed;
    }

    /// <summary>今の位置で対照が失敗したときの、この位置で走らせた変異の扱いの取り下げ</summary>
    /// <returns>新規 process での検査に回す計画</returns>
    public IReadOnlyList<MutantPlan> RefutePosition() =>
        Withdraw([.. held.Select(entry => entry.Plan)]);

    /// <summary>後の位置の不活性の実行が失敗したときの、今の worker での成功に基づく全ての扱いの取り下げ</summary>
    /// <returns>新規 process での検査に回す計画。生存の確定を伝え終えたものと、残りの単位を待つものを含む</returns>
    public IReadOnlyList<MutantPlan> RefuteWorker() => Withdraw([.. resting.Values]);

    /// <summary>worker を替えた後の、前の worker での成功に基づく扱いの記録の締め</summary>
    public void ChangeWorker() => resting.Clear();

    /// <summary>計画を決まったものにし、対照を待つ記録と worker に基づく記録から外す</summary>
    private MutantPlan[] Withdraw(MutantPlan[] plans)
    {
        foreach (var mutant in plans.Select(plan => plan.MutantId))
        {
            Isolate(mutant);
        }

        held.Clear();
        return plans;
    }

    /// <summary>証明できない変異を新規 process での検査に回す</summary>
    /// <param name="mutant">変異の連番</param>
    public void Isolate(MutantId mutant)
    {
        decided.Add(mutant);
        resting.Remove(mutant);
    }

    /// <summary>今の位置までの状態が元の実行と同じで、単位の失敗か全ての単位の成功で判定を確定できる変異か</summary>
    /// <param name="mutant">変異の連番</param>
    /// <returns>結果を確定できない理由がなければ真</returns>
    public bool Certifiable(MutantId mutant) => !doubts.ContainsKey(mutant);

    /// <summary>元の実行と違いうる状態で走る変異の記録。ここから後の失敗と、全ての被覆テストの成功を、新規 process での検査に回す</summary>
    /// <param name="plans">変異の計画</param>
    /// <param name="reason">結果を確定できない理由</param>
    public void Doubt(IReadOnlyList<MutantPlan> plans, string reason)
    {
        foreach (var plan in plans)
        {
            doubts.TryAdd(plan.MutantId, reason);
        }
    }

    /// <summary>不活性の実行でも対象とテストの状態が変わる位置を、変異を走らせない位置として外す。残りの位置は、失敗する単位を探すためだけに走らせる</summary>
    /// <param name="plans">その位置で未決の変異の計画</param>
    /// <param name="position">たどる順の位置</param>
    /// <param name="reason">結果を確定できない理由</param>
    /// <returns>試す位置が残らないので、新規 process での検査に回す計画</returns>
    public IReadOnlyList<MutantPlan> Bar(
        IReadOnlyList<MutantPlan> plans,
        int position,
        string reason
    )
    {
        Doubt(plans, reason);
        var exhausted = new List<MutantPlan>();
        foreach (var plan in plans)
        {
            barred[plan.MutantId].Add(position);
            remaining[plan.MutantId].Remove(position);
            if (remaining[plan.MutantId].Count == 0)
            {
                Isolate(plan.MutantId);
                exhausted.Add(plan);
            }
        }

        return exhausted;
    }

    /// <summary>被覆する一つの単位を変異を活性化して走らせた一歩からの扱い。証明できない扱いだけを直ちに決め、残りは位置の対照まで留める</summary>
    /// <param name="plan">変異の計画</param>
    /// <param name="position">走らせた単位のたどる順の位置</param>
    /// <param name="testIds">走らせた単位のテストの一意識別子</param>
    /// <param name="step">worker が返した一歩の結果</param>
    /// <returns>得た扱い。残りの被覆する単位を待つなら途中</returns>
    public WalkDecision Observe(
        MutantPlan plan,
        int position,
        IReadOnlyList<string> testIds,
        WorkerResponse.Stepped step
    )
    {
        var mutant = plan.MutantId;
        var (elapsed, executed) = effort[mutant];
        effort[mutant] = (elapsed + step.Ms, executed + (step.ExecutedTests ?? testIds.Count));
        if (step.Outcome == WorkerContract.OutcomeSurvived)
        {
            remaining[mutant].Remove(position);
            if (step.LibraryChanges.Count > 0)
            {
                Doubt(
                    [plan],
                    $"the mutant changed the state of a third-party library reached from {string.Join(", ", step.LibraryChanges.Take(3))}"
                );
            }
        }

        var decision = Judge(mutant, testIds, step);
        if (decision is WalkDecision.Killed && doubts.TryGetValue(mutant, out var doubt))
        {
            suspects[mutant] = position;
            decision = new WalkDecision.Isolate(doubt);
        }

        if (decision is WalkDecision.Isolate)
        {
            Isolate(mutant);
            return decision;
        }

        held.Add((plan, decision));
        if (decision is WalkDecision.Killed)
        {
            resting.Remove(mutant);
        }
        else
        {
            resting[mutant] = plan;
        }

        if (decision is not WalkDecision.Pending)
        {
            decided.Add(mutant);
        }

        return decision;
    }

    /// <summary>一歩の結果と、残りの被覆する単位と、結果を確定できない理由から決まる扱い。失敗を確定できるかは呼び出し側が決める</summary>
    private WalkDecision Judge(
        MutantId mutant,
        IReadOnlyList<string> testIds,
        WorkerResponse.Stepped step
    ) =>
        step.Outcome switch
        {
            WorkerContract.OutcomeKilled
                when step.FailedTestIds.Count > 0
                    && step.FailedTestIds.All(id => testIds.Contains(id, StringComparer.Ordinal)) =>
                new WalkDecision.Killed(step.FailedTestIds[0]),
            WorkerContract.OutcomeKilled => new WalkDecision.Isolate(
                "the failed test lies outside the step's unit"
            ),
            WorkerContract.OutcomeHitLimit => new WalkDecision.Isolate(
                "the probe budget was exhausted"
            ),
            WorkerContract.OutcomeSurvived when step.Reached != true => new WalkDecision.Isolate(
                "the covering unit did not reach the mutant"
            ),
            WorkerContract.OutcomeSurvived when step.Changes.Count > 0 => new WalkDecision.Isolate(
                "the mutant left the process state changed"
            ),
            WorkerContract.OutcomeSurvived when remaining[mutant].Count > 0 =>
                new WalkDecision.Pending(),
            WorkerContract.OutcomeSurvived => doubts.TryGetValue(mutant, out var doubt)
                ? new WalkDecision.Isolate(doubt)
                : new WalkDecision.Survived(),
            _ => new WalkDecision.Isolate(
                $"the worker reported an unknown outcome '{step.Outcome}'"
            ),
        };
}
