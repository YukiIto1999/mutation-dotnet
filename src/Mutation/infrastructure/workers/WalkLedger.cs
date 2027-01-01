using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>証明付き共有実行の進み具合と変異ごとの判定の決め方</summary>
/// <remarks>
/// 直列の対照で単位が並ぶ順の位置ごとに持つのはその単位のテストが通る未決の変異
/// 検出は事前状態が元の実行と同じことだけで決まる判定
/// 生存は被覆する全単位の成功と状態の復帰で決まる判定
/// 状態の指紋には見えない所も存在
/// 後に続く不活性の対照が失敗すれば同じ worker で確かめた成功は状態が戻った証明を失うので取り下げ
/// 検出は同じ単位の不活性の実行が直前と直後に成功したことで裏付けるので後の対照の失敗では取り下げない扱い
/// 不活性の実行でも対象とテストの状態が変わる位置は一度走らせると事前状態に戻せないので変異を走らせない位置として除外
/// 外した位置の後と不活性の実行で第三者の library の状態が変わった位置から後では変異を活性化した元の実行とは異なる状態から変異が走る可能性
/// 一度だけ登録するための条件を変えた変異は登録の済んだ状態から走ると元の実行では起きない二重の登録で失敗
/// そこでの検出も生存も確定せず失敗した単位を新規 process で先に試す扱い
/// </remarks>
public sealed partial class WalkLedger
{
    /// <summary>直列の対照の観測(単位を走らせた順を保持)</summary>
    private readonly WalkBasis basis;

    /// <summary>位置ごとにまとめた変異の計画(その位置のテストが通る変異が対象)</summary>
    private readonly Dictionary<int, List<MutantPlan>> byPosition = [];

    /// <summary>変異ごとにまだ成功を確かめていない被覆テストの位置</summary>
    private readonly Dictionary<MutantId, HashSet<int>> remaining = [];

    /// <summary>変異ごとにまとめた被覆テストの位置(事前状態に戻せないので変異を走らせずに外した位置)</summary>
    private readonly Dictionary<MutantId, HashSet<int>> barred = [];

    /// <summary>変異ごとに走らせた時間とテストの数</summary>
    private readonly Dictionary<MutantId, (double ElapsedMs, int Executed)> effort = [];

    /// <summary>元の実行と違いうる状態から走るので結果を確定できない変異とその理由</summary>
    private readonly Dictionary<MutantId, string> doubts = [];

    /// <summary>元の実行と違いうる状態から走って失敗した変異と失敗した単位の位置</summary>
    private readonly Dictionary<MutantId, int> suspects = [];

    /// <summary>扱いを決めた変異</summary>
    private readonly HashSet<MutantId> decided = [];

    /// <summary>今の位置で得た対照待ちの扱い</summary>
    private readonly List<(MutantPlan Plan, WalkDecision Decision)> held = [];

    /// <summary>今の worker での成功と状態の復帰に扱いが基づく変異の計画</summary>
    private readonly Dictionary<MutantId, MutantPlan> resting = [];

    /// <summary>証明付きで検査する計画とたどる順からの台帳の構築</summary>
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

    /// <summary>この位置のテストが通りこの位置でまだ成功を確かめていない未決の変異の計画</summary>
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

    /// <summary>
    /// 扱いの決まっていない全ての計画
    /// 対照を待つ扱いの計画も扱いの決まっていない計画
    /// </summary>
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

    /// <summary>扱いを全て決め終え今の worker でこの先を走らせても取り下げうる扱いがないかどうかを示す値</summary>
    /// <remarks>生存は後に続く不活性の実行を対照に使うので生存を確かめた worker では順の最後までたどる仕組み</remarks>
    public bool Finished =>
        decided.Count == remaining.Count && held.Count == 0 && resting.Count == 0;

    /// <summary>走らせた時間とテストの数</summary>
    /// <param name="mutant">変異の連番</param>
    /// <returns>この変異の一歩の所要時間の和と走らせた被覆テストの数</returns>
    public (double ElapsedMs, int Executed) Effort(MutantId mutant) => effort[mutant];

    /// <summary>新規 process での検査の実行形</summary>
    /// <remarks>
    /// たどる間に失敗した単位があれば先に試す対象をその単位だけに限定
    /// たどる間に失敗した単位がなければ変異を活性化してすでに成功した単位のテストは検出しそうにないので先に試すテストから除外
    /// </remarks>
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

    /// <summary>今の位置で得た扱いに検出があり単位を不活性でもう一度走らせて確かめる必要があるかどうかを示す値</summary>
    /// <remarks>単位が見えない状態を通して繰り返しに耐えなければ変異を活性化した二度目の実行の失敗は変異の検出に非該当</remarks>
    public bool NeedsControl => held.Exists(entry => entry.Decision is WalkDecision.Killed);

    /// <summary>今の位置の扱いの確定</summary>
    /// <returns>確定した計画と扱い</returns>
    public IReadOnlyList<(MutantPlan Plan, WalkDecision Decision)> Confirm()
    {
        var confirmed = held.ToArray();
        held.Clear();
        return confirmed;
    }

    /// <summary>今の位置で走らせた変異の扱いをその位置で対照が失敗したときに取り下げる処理</summary>
    /// <returns>新規 process での検査に回す計画</returns>
    public IReadOnlyList<MutantPlan> RefutePosition() =>
        Withdraw([.. held.Select(entry => entry.Plan)]);

    /// <summary>後の位置の不活性の実行が失敗したときに今の worker での成功に基づく全ての扱いを取り下げる処理</summary>
    /// <returns>
    /// 新規 process での検査に回す計画
    /// 生存の確定を伝え終えた計画と残りの単位を待つ計画も対象
    /// </returns>
    public IReadOnlyList<MutantPlan> RefuteWorker() => Withdraw([.. resting.Values]);

    /// <summary>worker を替えた後に前の worker での成功に基づく扱いの記録を締める処理</summary>
    public void ChangeWorker() => resting.Clear();

    /// <summary>計画を決まったものにして対照を待つ記録と worker に基づく記録から外す処理</summary>
    private MutantPlan[] Withdraw(MutantPlan[] plans)
    {
        foreach (var mutant in plans.Select(plan => plan.MutantId))
        {
            Isolate(mutant);
        }

        held.Clear();
        return plans;
    }

    /// <summary>証明できない変異を新規 process での検査に回す処理</summary>
    /// <param name="mutant">変異の連番</param>
    public void Isolate(MutantId mutant)
    {
        decided.Add(mutant);
        resting.Remove(mutant);
    }

    /// <summary>今の位置までの状態が元の実行と同じで単位の失敗か全ての単位の成功で判定を確定できる変異かどうかの判定</summary>
    /// <param name="mutant">変異の連番</param>
    /// <returns>結果を確定できない理由がなければ真</returns>
    public bool Certifiable(MutantId mutant) => !doubts.ContainsKey(mutant);

    /// <summary>
    /// 元の実行と違いうる状態で走る変異の記録
    /// 新規 process での検査に回すのはここから後の失敗と全ての被覆テストの成功
    /// </summary>
    /// <param name="plans">変異の計画</param>
    /// <param name="reason">結果を確定できない理由</param>
    public void Doubt(IReadOnlyList<MutantPlan> plans, string reason)
    {
        foreach (var plan in plans)
        {
            doubts.TryAdd(plan.MutantId, reason);
        }
    }

    /// <summary>不活性の実行でも対象とテストの状態が変わる位置を変異を走らせない位置として外し残りの位置は失敗する単位を探すためだけに走らせる処理</summary>
    /// <param name="plans">その位置で未決の変異の計画</param>
    /// <param name="position">たどる順の位置</param>
    /// <param name="reason">結果を確定できない理由</param>
    /// <returns>試す位置が残らないので新規 process での検査に回す計画</returns>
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
}
