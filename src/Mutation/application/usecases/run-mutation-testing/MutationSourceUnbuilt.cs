using System.Security.Cryptography;
using System.Text;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class MutationSource
{
    /// <summary>build の前に、変異を一件も作らないと決まった対象の準備結果。build する対象の位置は不在</summary>
    /// <remarks>
    /// 変更行の部分集合か `--mutate` の走行だけが評価を使い、それ以外の走行では全対象を build する
    /// 評価か build の前の差分の解決に失敗した対象は外さず、build の後の今の扱いに任せる
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="cancellation">評価を中断する要求</param>
    /// <returns>入力と同じ順の、build しない対象の準備結果か、build する対象の不在</returns>
    private async Task<Result<PreparedTarget, PipelineFailure>?[]> UnbuiltAsync(
        IReadOnlyList<TargetProjects> targets,
        MutationSelection selection,
        CancellationToken cancellation
    )
    {
        var unbuilt = new Result<PreparedTarget, PipelineFailure>?[targets.Count];
        var scope =
            selection.MutatePatterns.Count > 0
                ? MutationScope.FromPatterns(selection.MutatePatterns)
                : null;
        if (!selection.ChangedLinesOnly && scope is null)
        {
            return unbuilt;
        }

        var configuration = targets[0].Configuration;
        var compileItems = await EvaluateAsync(
                targets.Select(target => target.ProjectPath),
                configuration,
                cancellation
            )
            .ConfigureAwait(false);
        var reasons = new UnbuiltReason?[targets.Count];
        var changes = new ChangedLines?[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            reasons[index] = Exclusion(
                targets[index],
                selection,
                compileItems,
                scope,
                out changes[index]
            );
        }

        var excluded = Enumerable
            .Range(0, targets.Count)
            .Where(index => reasons[index] is not null)
            .ToArray();
        var testItems = selection.SinceRef is { Length: > 0 }
            ? await EvaluateAsync(
                    excluded.Select(index => targets[index].TestProjectPath),
                    configuration,
                    cancellation
                )
                .ConfigureAwait(false)
            : null;
        foreach (var index in excluded)
        {
            unbuilt[index] = Unbuilt(
                targets[index],
                reasons[index]!,
                compileItems[targets[index].ProjectPath]!,
                testItems,
                changes[index],
                selection
            );
        }

        return unbuilt;
    }

    /// <summary>対象一件を build しない理由。変更行の走行で差分を解決できなければ残す</summary>
    /// <param name="target">対象とテストの project の指定</param>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="compileItems">project の path から評価した Compile item への対応</param>
    /// <param name="scope">`--mutate` の範囲。指定しなければ不在</param>
    /// <param name="changes">変更行の走行で解決した差分。それ以外の走行か解決できなければ不在</param>
    /// <returns>変異を一件も作らないと決まるなら、その理由</returns>
    private UnbuiltReason? Exclusion(
        TargetProjects target,
        MutationSelection selection,
        Dictionary<string, IReadOnlyList<string>?> compileItems,
        MutationScope? scope,
        out ChangedLines? changes
    )
    {
        changes = null;
        if (selection.ChangedLinesOnly)
        {
            if (
                generateMutants
                    .ResolveChanges(selection, target.ProjectPath)
                    .IsFailed(out _, out var resolved) || resolved is null
            )
            {
                return null;
            }

            changes = resolved;
        }

        return BuildScope.Exclusion(
            target.ProjectPath,
            compileItems[target.ProjectPath],
            changes,
            scope
        );
    }

    /// <summary>重なりを除いた project の評価の、project の path から Compile item への対応</summary>
    private async Task<Dictionary<string, IReadOnlyList<string>?>> EvaluateAsync(
        IEnumerable<string> projects,
        string configuration,
        CancellationToken cancellation
    )
    {
        string[] distinct = [.. projects.Distinct(StringComparer.Ordinal)];
        var items = await evaluations
            .CompileItemsAsync(distinct, configuration, cancellation)
            .ConfigureAwait(false);
        return distinct
            .Zip(items)
            .ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
    }

    /// <summary>build しない対象一件の、候補の範囲の記録と同一性を持つ準備結果</summary>
    /// <remarks>
    /// 候補の範囲は、評価が示す対象とテストの Compile item だけの graph から選ぶ。参照する project の入力は build しないと読めないので、その変更は既知の入力にない file になる
    /// 同一性は再開記録の照合に使い、build しなかった理由と変わった file の並びから作る。生成も検査もしないので、再利用の保存とは照合しない
    /// </remarks>
    private Result<PreparedTarget, PipelineFailure> Unbuilt(
        TargetProjects target,
        UnbuiltReason reason,
        IReadOnlyList<string> compileItems,
        Dictionary<string, IReadOnlyList<string>?>? testItems,
        ChangedLines? resolved,
        MutationSelection selection
    )
    {
        var changes = resolved;
        if (changes is null)
        {
            var resolution = generateMutants.ResolveChanges(selection, target.ProjectPath);
            if (resolution.IsFailed(out var changeFailure, out var later))
            {
                return changeFailure;
            }

            changes = later;
        }

        var graph = new TargetGraph(
            new ProjectInputs(target.ProjectPath, compileItems, []),
            new ProjectInputs(target.TestProjectPath, testItems?[target.TestProjectPath] ?? [], []),
            [],
            []
        );
        var impact = GenerateMutants.Assess(changes, graph, selection);
        return Result.Succeeded<PreparedTarget>(
            new UnbuiltTarget(
                target,
                "",
                Path.GetFileNameWithoutExtension(target.ProjectPath),
                Result.Succeeded(UnbuiltIdentity(reason, changes)),
                impact?.Selection
            )
            {
                Unbuilt = reason,
            }
        );
    }

    /// <summary>build しない対象の同一性。理由と、変わった file と消えた file の並びの hash</summary>
    private static ReuseIdentity UnbuiltIdentity(UnbuiltReason reason, ChangedLines? changes)
    {
        var described = changes is null
            ? reason.Name
            : string.Join(
                '\n',
                [
                    reason.Name,
                    .. changes
                        .Files.Order(StringComparer.Ordinal)
                        .Select(path => changes.Deleted.Contains(path) ? "-" + path : path),
                ]
            );
        var digest =
            "unbuilt:"
            + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(described)));
        return new ReuseIdentity(digest, digest, Result.Succeeded(digest));
    }

    /// <summary>build しなかった対象。生成も検査もしない</summary>
    /// <param name="Request">元の対象指定</param>
    /// <param name="TestAssemblyPath">build しないので空</param>
    /// <param name="TargetAssemblyName">対象 project の名前</param>
    /// <param name="Identity">再開記録の照合に使う同一性</param>
    /// <param name="Selection">候補の範囲の記録</param>
    private sealed record UnbuiltTarget(
        TargetProjects Request,
        string TestAssemblyPath,
        string TargetAssemblyName,
        Result<ReuseIdentity, UnverifiedInput> Identity,
        CandidateSelection? Selection
    ) : PreparedTarget(Request, TestAssemblyPath, TargetAssemblyName, Identity, Selection)
    {
        /// <inheritdoc />
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) => throw new InvalidOperationException("build しなかった対象からは変異を生成しない");
    }
}
