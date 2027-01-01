using Microsoft.CodeAnalysis;
using Mutation.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>変異候補の収集と schemata の連番の割り当て</summary>
public static partial class MutationNumbering
{
    private readonly record struct Identified(
        MutationCandidate Candidate,
        string? Key,
        SourcePatch? Patch,
        string? DocumentSha256
    );

    /// <summary>選別方針に沿った全構文木からの候補の収集と採番</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <param name="cancellation">候補収集と診断を中断する要求</param>
    /// <returns>採番済みの候補と変異の素性の一式</returns>
    public static async Task<CollectedMutations> CollectAsync(
        LoadedTarget target,
        MutationPolicy policy,
        CancellationToken cancellation = default
    )
    {
        var baseDirectory =
            target.Arguments.BaseDirectory ?? Path.GetDirectoryName(target.OriginalOutputPath)!;
        var operators = CandidateCollector.OperatorsFor(policy.Operators);
        var gathered =
            new List<(
                SyntaxTree Tree,
                IReadOnlyList<MutationCandidate> Candidates,
                List<MutationCandidate> Source
            )>();
        foreach (var tree in target.SourceTrees)
        {
            cancellation.ThrowIfCancellationRequested();
            if (
                !policy.IncludesFile(
                    tree.FilePath,
                    Path.GetRelativePath(baseDirectory, tree.FilePath)
                )
            )
                continue;
            var root = await tree.GetRootAsync(cancellation).ConfigureAwait(false);
            var source = new List<MutationCandidate>();
            var candidates = CandidateCollector.Collect(
                root,
                target.OriginalCompilation.GetSemanticModel(tree),
                operators,
                policy,
                source
            );
            if (candidates.Count != 0 || source.Count != 0)
                gathered.Add((tree, candidates, source));
        }

        SourceAdmission? admission = null;
        try
        {
            var collected = await PartitionAsync(
                    gathered,
                    () => admission ??= SourceAdmission.Open(target, cancellation),
                    baseDirectory,
                    cancellation
                )
                .ConfigureAwait(false);
            return Number(collected);
        }
        finally
        {
            admission?.Dispose();
        }
    }

    private static CollectedMutations Number(
        List<(SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source)> collected
    )
    {
        var mutants = new List<Mutant>();
        var numberedByTree = new Dictionary<SyntaxTree, IReadOnlyList<(int, MutationCandidate)>>(
            collected.Count
        );
        var nextId = 0;
        foreach (var (tree, candidates, _) in collected)
        {
            var numbered = new List<(int, MutationCandidate)>(candidates.Count);
            foreach (var entry in candidates)
            {
                var id = nextId++;
                numbered.Add((id, entry.Candidate));
                mutants.Add(ToMutant(id, entry, tree));
            }

            if (numbered.Count != 0)
                numberedByTree.Add(tree, numbered);
        }

        var sourceOnly = new List<Mutant>();
        foreach (var (tree, _, candidates) in collected)
        {
            foreach (var entry in candidates)
            {
                sourceOnly.Add(ToMutant(nextId++, entry, tree));
            }
        }

        return new CollectedMutations(numberedByTree, mutants) { SourceOnly = sourceOnly };
    }

    /// <summary>元の候補の単体編集による識別</summary>
    /// <param name="candidate">正規化前の候補</param>
    /// <param name="document">元のソース文書</param>
    /// <param name="patch">元の文書への単体編集(表せなければ不在)</param>
    /// <returns>
    /// 単体編集と識別に使った文書
    /// 元のバイト列を照合できなければ鍵と編集は不在
    /// </returns>
    private static Identified Identify(
        MutationCandidate candidate,
        SourceDocument document,
        SourcePatch? patch
    ) =>
        document.Sha256 is { } sha && patch is not null
            ? new(
                candidate,
                ReferenceKeys.Of(document.RelativePath, sha, candidate.OperatorName, patch),
                patch,
                sha
            )
            : new(candidate, null, null, null);

    /// <summary>候補から報告用の変異の素性への写像(断片は 200 字で切り詰め)</summary>
    private static Mutant ToMutant(int id, Identified entry, SyntaxTree tree)
    {
        var candidate = entry.Candidate;
        var span = candidate.ReportTarget.GetLocation().GetLineSpan();
        var original = candidate.ReportTarget.ToString();
        return new Mutant(
            new MutantId(id),
            candidate.OperatorName,
            tree.FilePath,
            new SourceSpan(
                span.StartLinePosition.Line + 1,
                span.StartLinePosition.Character + 1,
                span.EndLinePosition.Line + 1,
                span.EndLinePosition.Character + 1
            ),
            original.Length <= 200 ? original : original[..200],
            candidate.ReplacementText.Length <= 200
                ? candidate.ReplacementText
                : candidate.ReplacementText[..200],
            candidate.InStaticContext
        )
        {
            ReferenceKey = entry.Key,
            SourceEdit = entry.Patch,
            SourceDocumentSha256 = entry.DocumentSha256,
        };
    }
}

/// <summary>候補収集と採番の成果一式</summary>
/// <param name="NumberedByTree">構文木ごとの採番済み候補</param>
/// <param name="Mutants">採番順の全変異の素性</param>
public sealed record CollectedMutations(
    IReadOnlyDictionary<
        SyntaxTree,
        IReadOnlyList<(int Id, MutationCandidate Candidate)>
    > NumberedByTree,
    IReadOnlyList<Mutant> Mutants
)
{
    /// <summary>
    /// 高速経路で意味を保てず単体で実行する候補
    /// ID は高速経路と重ならない値
    /// </summary>
    public IReadOnlyList<Mutant> SourceOnly { get; init; } = [];
}
