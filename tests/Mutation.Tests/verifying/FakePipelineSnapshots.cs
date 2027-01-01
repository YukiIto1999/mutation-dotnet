using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>前回の保存からの再構築・判定の継承・前回の検出テストの読み出しを記録する port の代役</summary>
internal sealed partial class FakePipeline
{
    /// <summary>対象の名前から前回の保存との完全一致で再構築する結果への対応(既定は不一致)</summary>
    public Func<string, TargetResult?> OnRebuild { get; init; } = _ => null;

    /// <summary>変異の一覧に前回の保存から継承する判定を対応付ける関数(既定は継承なし)</summary>
    public Func<
        IReadOnlyList<Mutant>,
        IReadOnlyDictionary<MutantId, MutantVerdict>
    >? OnInherit { get; init; }

    /// <summary>変異の一覧から前回の保存が記す検出テストの表示名への対応(既定は記録なし)</summary>
    public Func<
        IReadOnlyList<Mutant>,
        IReadOnlyDictionary<MutantId, string>
    >? OnPriorKillers { get; init; }

    /// <summary>前回の検出テストを求められた回数</summary>
    public int PriorKillersRead { get; private set; }

    /// <summary>前回の保存との照合を求められた対象の名前</summary>
    public List<string> Consulted { get; } = [];

    /// <summary>判定の継承が受けた今回の入力と観測(呼び出しごとに一つ)</summary>
    public List<InheritanceQuery> Inherited { get; } = [];

    /// <inheritdoc />
    public TargetResult? TryRebuild(
        string snapshotPath,
        Result<ReuseIdentity, UnverifiedInput> identity,
        string targetName
    )
    {
        Consulted.Add(targetName);
        return OnRebuild(targetName);
    }

    /// <inheritdoc />
    public Inheritance Inherit(InheritanceQuery query)
    {
        Inherited.Add(query);
        return OnInherit is { } behavior
            ? new Inheritance(behavior(query.Mutants), null)
            : new Inheritance(
                new Dictionary<MutantId, MutantVerdict>(),
                new InheritanceGap.NoSave()
            );
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, string> PriorKillers(
        string snapshotPath,
        IReadOnlyList<Mutant> mutants
    )
    {
        PriorKillersRead++;
        return OnPriorKillers is { } behavior
            ? behavior(mutants)
            : new Dictionary<MutantId, string>();
    }
}
