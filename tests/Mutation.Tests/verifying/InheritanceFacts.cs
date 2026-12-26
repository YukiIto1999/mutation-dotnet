using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>前回の判定を継承する一対象の走行が、今回の観測で決まる判定を優先し、strict では無作為な標本を実行し直して照合することの検査</summary>
/// <remarks>標本は走行ごとに無作為に選ぶので、どの変異が選ばれても同じ結果になる入力だけを使う</remarks>
public sealed class InheritanceFacts
{
    /// <summary>今回の観測で決まる未被覆と static 除外は前回の判定より優先し、実行を求めた変異だけが継承すること</summary>
    /// <remarks>連番 0 は被覆され、1 は被覆されず、2 と 3 は static で除外する。3 は単体の source の変異</remarks>
    [Test]
    public async Task Only_mutants_the_current_plan_would_execute_inherit()
    {
        var scene = new ReferenceScene();
        var covered = FakePipeline.MutantOf(0);
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [covered, FakePipeline.MutantOf(1), FakePipeline.MutantOf(2) with { InStaticContext = true }],
            SourceOnly = [SourceFallbackHarness.Member(3, "k3") with { InStaticContext = true }],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            Baseline = FakePipeline.ProfileOf([covered]),
            OnInherit = All(new MutantVerdict.Killed("earlier")),
        };
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(FakePipeline.Review with { ExcludeStatic = true }, withBaseline: true, progress);

        await Assert.That(result.Verdicts).IsEquivalentTo(new Dictionary<MutantId, MutantVerdict>
        {
            [new(0)] = new MutantVerdict.Killed("earlier"), [new(1)] = new MutantVerdict.NoCoverage(),
            [new(2)] = new MutantVerdict.Ignored(), [new(3)] = new MutantVerdict.Ignored(),
        });
        await Assert.That(result.InheritedMutantIds!.Select(id => id.Value)).IsEquivalentTo([0]);
        await Assert.That(progress.OfType<RunProgress.VerdictsInherited>().Single().Count).IsEqualTo(1);
        await Assert.That(pipeline.Executed).IsEmpty();
    }

    /// <summary>前回の未被覆は、直列の対照が無く新規 process で到達を確かめる走行でも、今回の基準実行が到達を見ていない変異だけが継承すること</summary>
    /// <param name="reached">今回の基準実行がこの変異を通ったか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_earlier_no_coverage_is_inherited_only_by_a_mutant_still_unreached(bool reached)
    {
        var mutants = Enumerable.Range(0, 11).Select(FakePipeline.MutantOf).ToArray();
        var pipeline = new FakePipeline("Target")
        {
            Mutants = mutants,
            Baseline = FakePipeline.ProfileOf(reached ? mutants : []),
            OnInherit = All(new MutantVerdict.NoCoverage()),
            OnExecute = plans => FakePipeline.Verdicts(plans, _ => new MutantVerdict.Survived()),
        };

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true);

        await Assert.That(pipeline.Executed.Single().Count).IsEqualTo(reached ? 11 : 2);
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.NoCoverage)).IsEqualTo(reached ? 0 : 9);
    }

    /// <summary>strict の継承の照合は、不活性対照でなく直列の対照で観測した被覆を使うこと</summary>
    [Test]
    public async Task Strict_compares_the_coverage_of_the_serial_control()
    {
        var pipeline = new FakePipeline("Target") { Baseline = Walked([FakePipeline.MutantOf(0)]) };

        await pipeline.JudgeAsync(Strict, withBaseline: true);

        await Assert.That(pipeline.Inherited.Single().Baseline!.Coverage).IsEqualTo(pipeline.Baseline.Walk!.Coverage);
        await Assert.That(pipeline.Saved.Single().Baseline!.Coverage).IsEqualTo(pipeline.Baseline.Walk.Coverage);
    }

    /// <summary>strict が継承した判定の一割を切り上げた件数だけ実行し直して一致を確かめ、残りを継承し、前回の検出テストは読まないこと</summary>
    /// <param name="inherited">継承できた判定の件数</param>
    /// <param name="sampled">実行し直す件数</param>
    [Test]
    [Arguments(10, 1)]
    [Arguments(15, 2)]
    public async Task Strict_reruns_a_sample_of_inherited_verdicts_and_keeps_the_rest_when_it_agrees(int inherited, int sampled)
    {
        var pipeline = Inheriting(inherited, new MutantVerdict.Killed("earlier"));
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert.That(pipeline.PriorKillersRead).IsEqualTo(0);
        await Assert.That(pipeline.Executed.Single().Count).IsEqualTo(sampled);
        await Assert.That(progress.OfType<RunProgress.VerdictsInherited>().Single().Count).IsEqualTo(inherited - sampled);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>().Single()).IsEqualTo(new RunProgress.InheritanceAudited(sampled, 0));
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Killed { KillerTest: "earlier" })).IsEqualTo(inherited - sampled);
        await Assert.That(result.InheritedMutantIds!.Count).IsEqualTo(inherited - sampled);
        await Assert.That(progress.OfType<RunProgress.SourceRouted>()).IsEmpty();
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>照合が食い違えば、織り込んだ変異と単体の source の変異のどちらが標本でも、両方の継承をやめて全件を実行し、確かめた判定だけを記録に残すこと</summary>
    [Test]
    public async Task A_disagreeing_sample_reruns_every_inherited_mutant_of_both_kinds()
    {
        var scene = new ReferenceScene();
        Mutant[] replayed = [.. Enumerable.Range(10, 5).Select(id => SourceFallbackHarness.Member(id, $"k{id}"))];
        scene.Candidates = [.. replayed.Select(mutant => scene.Candidate(mutant.ReferenceKey))];
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [.. Enumerable.Range(0, 5).Select(FakePipeline.MutantOf)],
            SourceOnly = replayed,
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnInherit = mutants => mutants.ToDictionary(
                mutant => mutant.Id, mutant => mutant.ReferenceKey is null ? new MutantVerdict.Survived() : (MutantVerdict)new MutantVerdict.CompileError("CS0019")),
        };
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>().Single()).IsEqualTo(new RunProgress.InheritanceAudited(1, 1));
        await Assert.That(result.Verdicts).IsEquivalentTo(Enumerable.Range(0, 5)
            .Select(id => KeyValuePair.Create(new MutantId(id), (MutantVerdict)new MutantVerdict.Killed(FakePipeline.TestName)))
            .Concat(replayed.Select(mutant => KeyValuePair.Create(mutant.Id, (MutantVerdict)new MutantVerdict.Survived()))).ToDictionary());
        await Assert.That(result.InheritedMutantIds ?? new HashSet<MutantId>()).IsEmpty();
        await Assert.That(pipeline.Executed.Sum(plans => plans.Count)).IsEqualTo(5);
        await Assert.That(scene.Builds.Count(build => build.Built != ReferenceScene.Original)).IsEqualTo(5);
        await Assert.That(pipeline.Begun[1].Verdicts.Values.Count(verdict => verdict is not MutantVerdict.Unjudged)).IsEqualTo(1);
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>機の負荷で確かめられなかった標本は継承した判定を保ち、一件も確かめられなければ継承を裏付けられないので全件を実行すること</summary>
    /// <param name="settled">二件の標本のうち判定を確かめられた件数</param>
    /// <param name="executed">実行の回ごとの変異の件数</param>
    [Test]
    [Arguments(1, new[] { 2 })]
    [Arguments(0, new[] { 2, 18 })]
    public async Task A_sample_the_machine_could_not_measure_supports_nothing(int settled, int[] executed)
    {
        var rounds = 0;
        var pipeline = Inheriting(20, new MutantVerdict.Killed("earlier"), plans =>
        {
            var measured = rounds++ == 0 ? plans.Take(settled).Select(plan => plan.MutantId).ToHashSet() : [.. plans.Select(plan => plan.MutantId)];
            return FakePipeline.Verdicts(plans, plan => measured.Contains(plan.MutantId)
                ? new MutantVerdict.Killed("fresh")
                : new MutantVerdict.Unjudged(new UnjudgedCause.ContendedTimeout(1)));
        });
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert.That(pipeline.Executed.Select(plans => plans.Count).ToArray()).IsEquivalentTo(executed);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>().Single()).IsEqualTo(new RunProgress.InheritanceAudited(settled, 0));
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Killed { KillerTest: "earlier" })).IsEqualTo(settled == 0 ? 0 : 19);
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Unjudged)).IsEqualTo(settled == 0 ? 2 : 0);
    }

    /// <summary>照合の途中で取り消された走行は、標本を未判定のまま報告し、継承した判定は標本の分も次の走行のために保存すること</summary>
    [Test]
    public async Task A_cancelled_audit_reports_the_sample_as_unjudged_and_saves_every_inherited_verdict()
    {
        using var cancellation = new CancellationTokenSource();
        var pipeline = Inheriting(10, new MutantVerdict.Killed("earlier"), plans =>
        {
            cancellation.Cancel();
            return FakePipeline.Verdicts(plans, _ => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()));
        });
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress, cancellation.Token);

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>()).IsEmpty();
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Unjudged)).IsEqualTo(1);
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Killed)).IsEqualTo(9);
        await Assert.That(pipeline.Saved.Single().Verdicts.Values.All(verdict => verdict is MutantVerdict.Killed)).IsTrue();
    }

    /// <summary>単体の source で判定する変異を持つ対象も前回の判定を継承し、継承した変異のために基準経路を使わず、残りの判定を確定するたびに記録に追記すること</summary>
    [Test]
    public async Task A_target_with_source_mutants_inherits_and_judges_only_the_rest()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        var pipeline = new FakePipeline("Target")
        {
            SourceOnly = [SourceFallbackHarness.Member(1, "k1"), SourceFallbackHarness.Member(2, "k2")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnInherit = _ => new Dictionary<MutantId, MutantVerdict>
            {
                [new(0)] = new MutantVerdict.Killed("earlier"), [new(1)] = new MutantVerdict.CompileError("CS0019"),
            },
        };

        var result = await pipeline.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert.That(result.Verdicts).IsEquivalentTo(new Dictionary<MutantId, MutantVerdict>
        {
            [new(0)] = new MutantVerdict.Killed("earlier"), [new(1)] = new MutantVerdict.CompileError("CS0019"), [new(2)] = new MutantVerdict.Survived(),
        });
        await Assert.That(pipeline.Inherited.Single().SourceReplayed.Select(id => id.Value)).IsEquivalentTo([1, 2]);
        await Assert.That(pipeline.Executed).IsEmpty();
        await Assert.That(scene.Builds.Select(build => build.Built)).IsEquivalentTo([ReferenceScene.Original, "k2"]);
        await Assert.That(pipeline.Appended).IsEquivalentTo([(new MutantId(2), (MutantVerdict)new MutantVerdict.Survived())]);
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>既定の strict の制御</summary>
    private static ExecutionSettings Strict { get; } = new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);

    /// <summary>全変異に同じ判定を継承させる前回の保存</summary>
    private static Func<IReadOnlyList<Mutant>, IReadOnlyDictionary<MutantId, MutantVerdict>> All(MutantVerdict verdict) =>
        mutants => mutants.ToDictionary(mutant => mutant.Id, _ => verdict);

    /// <summary>織り込んだ変異だけを持ち、その全件が同じ判定を継承できる一対象</summary>
    /// <param name="count">変異の件数</param>
    /// <param name="verdict">継承する判定</param>
    /// <param name="execute">実行の結果。不在なら全件を検出する</param>
    private static FakePipeline Inheriting(int count, MutantVerdict verdict, Func<IReadOnlyList<MutantPlan>, OrchestrationResult>? execute = null) =>
        new("Target")
        {
            Mutants = [.. Enumerable.Range(0, count).Select(FakePipeline.MutantOf)], OnInherit = All(verdict), OnExecute = execute,
        };

    /// <summary>不活性対照は被覆を持たず、直列の対照が指定の変異の被覆を持つ観測</summary>
    /// <param name="reached">直列の対照で名簿の先頭のテストが通った変異</param>
    private static BaselineProfile Walked(IEnumerable<Mutant> reached)
    {
        var serial = FakePipeline.ProfileOf(reached);
        return FakePipeline.ProfileOf([]) with
        {
            Walk = new WalkBasis([[new TestIndex(0)]], serial.Coverage, serial.Roster, serial.Tests, new HashSet<TestIndex>()),
        };
    }
}
