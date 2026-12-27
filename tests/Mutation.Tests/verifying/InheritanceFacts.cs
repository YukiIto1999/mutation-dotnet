using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>前回の判定を継承する一対象の走行が、今回の観測で決まる判定を優先し、strict では無作為な標本を実行し直して照合することの検査</summary>
/// <remarks>標本は走行ごとに無作為に選ぶので、どの変異が選ばれても同じ結果になる入力だけを使う</remarks>
public sealed partial class InheritanceFacts
{
    /// <summary>今回の観測で決まる未被覆と static 除外は前回の判定より優先し、実行を求めた変異だけが継承し、その内訳を実行の前に伝えること</summary>
    /// <remarks>連番 0 は被覆され、1 と 4 は被覆されず、2 と 3 は static で除外する。3 は単体の source の変異</remarks>
    [Test]
    public async Task Only_mutants_the_current_plan_would_execute_inherit()
    {
        var scene = new ReferenceScene();
        var covered = FakePipeline.MutantOf(0);
        var pipeline = new FakePipeline("Target")
        {
            Mutants =
            [
                covered,
                FakePipeline.MutantOf(1),
                FakePipeline.MutantOf(2) with
                {
                    InStaticContext = true,
                },
                FakePipeline.MutantOf(4),
            ],
            SourceOnly = [SourceFallbackHarness.Member(3, "k3") with { InStaticContext = true }],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            Baseline = FakePipeline.ProfileOf([covered]),
            OnInherit = All(new MutantVerdict.Killed("earlier")),
        };
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(
            FakePipeline.Review with
            {
                ExcludeStatic = true,
            },
            withBaseline: true,
            progress
        );

        await Assert
            .That(result.Verdicts)
            .IsEquivalentTo(
                new Dictionary<MutantId, MutantVerdict>
                {
                    [new(0)] = new MutantVerdict.Killed("earlier"),
                    [new(1)] = new MutantVerdict.NoCoverage(),
                    [new(2)] = new MutantVerdict.Ignored(),
                    [new(3)] = new MutantVerdict.Ignored(),
                    [new(4)] = new MutantVerdict.NoCoverage(),
                }
            );
        await Assert.That(result.InheritedMutantIds!.Select(id => id.Value)).IsEquivalentTo([0]);
        await Assert
            .That(progress.OfType<RunProgress.VerdictsInherited>().Single().Count)
            .IsEqualTo(1);
        await Assert
            .That(progress.OfType<RunProgress.ExecutionPlanned>().Single())
            .IsEqualTo(new RunProgress.ExecutionPlanned(0, NoCoverage: 2, ExcludedStatic: 1));
        await Assert.That(pipeline.Executed).IsEmpty();
    }

    /// <summary>前回の未被覆は、直列の対照が無く新規 process で到達を確かめる走行でも、今回の基準実行が到達を見ていない変異だけが継承すること</summary>
    /// <param name="reached">今回の基準実行がこの変異を通ったか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_earlier_no_coverage_is_inherited_only_by_a_mutant_still_unreached(
        bool reached
    )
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
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.NoCoverage))
            .IsEqualTo(reached ? 0 : 9);
    }

    /// <summary>strict の継承の照合は、不活性対照でなく直列の対照で観測した被覆を使うこと</summary>
    [Test]
    public async Task Strict_compares_the_coverage_of_the_serial_control()
    {
        var pipeline = new FakePipeline("Target") { Baseline = Walked([FakePipeline.MutantOf(0)]) };

        await pipeline.JudgeAsync(Strict, withBaseline: true);

        await Assert
            .That(pipeline.Inherited.Single().Baseline.Coverage)
            .IsEqualTo(pipeline.Baseline.Walk!.Coverage);
        await Assert
            .That(pipeline.Saved.Single().Baseline.Coverage)
            .IsEqualTo(pipeline.Baseline.Walk.Coverage);
    }

    /// <summary>単体の source で判定する変異を持つ対象も前回の判定を継承し、継承した変異のために基準経路を使わず、残りの判定を確定するたびに記録に追記すること</summary>
    [Test]
    public async Task A_target_with_source_mutants_inherits_and_judges_only_the_rest()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        var pipeline = new FakePipeline("Target")
        {
            SourceOnly =
            [
                SourceFallbackHarness.Member(1, "k1"),
                SourceFallbackHarness.Member(2, "k2"),
            ],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnInherit = _ => new Dictionary<MutantId, MutantVerdict>
            {
                [new(0)] = new MutantVerdict.Killed("earlier"),
                [new(1)] = new MutantVerdict.CompileError("CS0019"),
            },
        };

        var result = await pipeline.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert
            .That(result.Verdicts)
            .IsEquivalentTo(
                new Dictionary<MutantId, MutantVerdict>
                {
                    [new(0)] = new MutantVerdict.Killed("earlier"),
                    [new(1)] = new MutantVerdict.CompileError("CS0019"),
                    [new(2)] = new MutantVerdict.Survived(),
                }
            );
        await Assert
            .That(pipeline.Inherited.Single().SourceReplayed.Select(id => id.Value))
            .IsEquivalentTo([1, 2]);
        await Assert.That(pipeline.Executed).IsEmpty();
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo([ReferenceScene.Original, "k2"]);
        await Assert
            .That(pipeline.Appended)
            .IsEquivalentTo([(new MutantId(2), (MutantVerdict)new MutantVerdict.Survived())]);
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>既定の strict の制御</summary>
    private static ExecutionSettings Strict { get; } =
        new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);

    /// <summary>全変異に同じ判定を継承させる前回の保存</summary>
    private static Func<IReadOnlyList<Mutant>, IReadOnlyDictionary<MutantId, MutantVerdict>> All(
        MutantVerdict verdict
    ) => mutants => mutants.ToDictionary(mutant => mutant.Id, _ => verdict);

    /// <summary>不活性対照は被覆を持たず、直列の対照が指定の変異の被覆を持つ観測</summary>
    /// <param name="reached">直列の対照で名簿の先頭のテストが通った変異</param>
    private static BaselineProfile Walked(IEnumerable<Mutant> reached)
    {
        var serial = FakePipeline.ProfileOf(reached);
        return FakePipeline.ProfileOf([]) with
        {
            Walk = new WalkBasis(
                [
                    [new TestIndex(0)],
                ],
                serial.Coverage,
                serial.Roster,
                serial.Tests,
                new HashSet<TestIndex>()
            ),
        };
    }
}
