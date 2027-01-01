using System.Security.Cryptography;
using System.Text;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class MutationSource
{
    /// <summary>
    /// 差分を解決できないことによる失敗か変異を一件も作らないことが build の前に決まった対象の準備結果
    /// build する対象の位置は不在
    /// </summary>
    /// <remarks>
    /// 差分運用の基点を解けない対象は build しても結果が変わらないのでここで失敗扱い
    /// 評価を使うのは変更行の部分集合か `--mutate` の走行だけ
    /// それ以外の走行では差分を解けた全対象の build
    /// 評価に失敗した対象も外さずに行う build
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="cancellation">評価を中断する要求</param>
    /// <returns>入力と同じ順の列(build しない対象の位置は準備結果で build する対象の位置は不在)</returns>
    private async Task<Result<PreparedTarget, PipelineFailure>?[]> UnbuiltAsync(
        IReadOnlyList<TargetProjects> targets,
        MutationSelection selection,
        CancellationToken cancellation
    )
    {
        var unbuilt = new Result<PreparedTarget, PipelineFailure>?[targets.Count];
        var changes = ResolveEach(targets, selection, unbuilt);
        var scope =
            selection.MutatePatterns.Count > 0
                ? MutationScope.FromPatterns(selection.MutatePatterns)
                : null;
        if (!selection.ChangedLinesOnly && scope is null)
        {
            return unbuilt;
        }

        var resolved = Enumerable
            .Range(0, targets.Count)
            .Where(index => !unbuilt[index].HasValue)
            .ToArray();
        var configuration = targets[0].Configuration;
        var compileItems = await EvaluateAsync(
                resolved.Select(index => targets[index].ProjectPath),
                configuration,
                cancellation
            )
            .ConfigureAwait(false);
        var reasons = new UnbuiltReason?[targets.Count];
        foreach (var index in resolved)
        {
            reasons[index] = BuildScope.Exclusion(
                targets[index].ProjectPath,
                compileItems[targets[index].ProjectPath],
                selection.ChangedLinesOnly ? changes[index] : null,
                scope
            );
        }

        var excluded = resolved.Where(index => reasons[index] is not null).ToArray();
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

    /// <summary>
    /// 対象ごとの差分の解決
    /// 差分を解決できない対象の準備結果に置くのはその失敗
    /// </summary>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="unbuilt">対象と同じ順に並ぶ準備結果(失敗の置き先)</param>
    /// <returns>
    /// 対象と同じ順の差分
    /// 差分運用でないか解決できない対象の位置は不在
    /// </returns>
    private ChangedLines?[] ResolveEach(
        IReadOnlyList<TargetProjects> targets,
        MutationSelection selection,
        Result<PreparedTarget, PipelineFailure>?[] unbuilt
    )
    {
        var changes = new ChangedLines?[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            if (
                generateMutants
                    .ResolveChanges(selection, targets[index].ProjectPath)
                    .IsFailed(out var failure, out changes[index])
            )
            {
                unbuilt[index] = failure;
            }
        }

        return changes;
    }

    /// <summary>重なりを除いた project の評価による project の path から Compile item への対応</summary>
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

    /// <summary>build しない対象一件について候補の範囲の記録と同一性を持つ準備結果</summary>
    /// <remarks>
    /// 候補の範囲の選択元は評価が示す対象とテストの Compile item だけの graph
    /// 参照する project の入力は build しないと読めないのでその変更は既知の入力にない file
    /// 再開記録の照合に使う同一性は build しなかった理由と変わった file の並びから作る値
    /// 生成も検査もしないので再利用の保存との照合はなし
    /// </remarks>
    private static Result<PreparedTarget, PipelineFailure> Unbuilt(
        TargetProjects target,
        UnbuiltReason reason,
        IReadOnlyList<string> compileItems,
        Dictionary<string, IReadOnlyList<string>?>? testItems,
        ChangedLines? changes,
        MutationSelection selection
    )
    {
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

    /// <summary>
    /// build しない対象の同一性
    /// 理由に加えて変わった file と消えた file の並びを使って求める hash
    /// </summary>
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

    /// <summary>build しなかった対象(生成も検査もなし)</summary>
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
