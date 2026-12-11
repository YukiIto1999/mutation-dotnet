using Mutation.Domain;
using Microsoft.CodeAnalysis;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>変異候補の収集と、schemata の連番の割り当て</summary>
public static partial class MutationNumbering
{
    private readonly record struct Identified(MutationCandidate Candidate, string? Key, SourcePatch? Patch, string? DocumentSha256);

    /// <summary>選別方針に沿った全構文木からの候補の収集と採番</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <param name="cancellation">候補収集と診断を中断する要求</param>
    /// <returns>採番済みの候補と変異の素性の一式</returns>
    public static async Task<CollectedMutations> CollectAsync(LoadedTarget target, MutationPolicy policy, CancellationToken cancellation = default)
    {
        var baseDirectory = target.Arguments.BaseDirectory ?? Path.GetDirectoryName(target.OriginalOutputPath) ?? ".";
        var operators = CandidateCollector.OperatorsFor(policy.Operators);
        var gathered = new List<(SyntaxTree Tree, IReadOnlyList<MutationCandidate> Candidates, List<MutationCandidate> Source)>();
        var staticTypes = new Dictionary<SyntaxTree, IReadOnlyDictionary<string, string>>();
        foreach (var tree in target.SourceTrees)
        {
            cancellation.ThrowIfCancellationRequested();
            var selected = policy.IncludesFile(tree.FilePath, Path.GetRelativePath(baseDirectory, tree.FilePath));
            if (!selected && target.AggregateCoverageOnly) continue;
            var root = await tree.GetRootAsync(cancellation).ConfigureAwait(false);
            if (!selected && !root.ContainsAnnotations) continue;
            var model = target.OriginalCompilation.GetSemanticModel(tree);
            if (root.ContainsAnnotations) staticTypes.Add(tree, StaticInitializerIndex.Build(root, model));
            var source = new List<MutationCandidate>();
            var candidates = selected ? CandidateCollector.Collect(root, model, operators, policy, source) : [];
            if (candidates.Count == 0 && source.Count == 0 && !root.ContainsAnnotations) continue;
            gathered.Add((tree, candidates, source));
        }

        SourceAdmission? admission = null;
        try
        {
            var collected = await PartitionAsync(gathered, () => admission ??= new SourceAdmission(target, cancellation), baseDirectory, cancellation)
                .ConfigureAwait(false);
            return Number(collected, staticTypes);
        }
        finally
        {
            admission?.Dispose();
        }
    }

    private static CollectedMutations Number(
        List<(SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source)> collected,
        Dictionary<SyntaxTree, IReadOnlyDictionary<string, string>> staticTypes)
    {
        var mutants = new List<Mutant>();
        var numberedByTree = new Dictionary<SyntaxTree, IReadOnlyList<(int, MutationCandidate)>>(collected.Count);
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

            numberedByTree[tree] = numbered;
        }

        var sourceOnly = new List<Mutant>();
        foreach (var (tree, _, candidates) in collected)
        {
            foreach (var entry in candidates)
            {
                sourceOnly.Add(ToMutant(nextId++, entry, tree));
            }
        }

        return new CollectedMutations(numberedByTree, mutants, staticTypes) { SourceOnly = sourceOnly };
    }

    /// <summary>元の候補の単体編集による識別</summary>
    /// <param name="candidate">正規化前の候補</param>
    /// <param name="document">元のソース文書</param>
    /// <param name="edited">同じ編集を適用した構文木</param>
    /// <returns>単体編集と識別に使った文書。元のバイト列を照合できなければ鍵と編集は不在</returns>
    private static Identified Identify(MutationCandidate candidate, SourceDocument document, out SyntaxTree? edited)
    {
        var rendering = SourceEdits.Render(candidate, document.Tree, out edited);
        return document.Sha256 is { } sha && rendering is SourceRendering.Rendered rendered
            ? new(candidate, ReferenceKeys.Of(document.RelativePath, sha, candidate.OperatorName, rendered.Patch), rendered.Patch, sha)
            : new(candidate, null, null, null);
    }

    /// <summary>候補から報告用の変異の素性への写像。断片は 200 字で切る</summary>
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
            candidate.ReplacementText.Length <= 200 ? candidate.ReplacementText : candidate.ReplacementText[..200],
            candidate.InStaticContext
        ) { ReferenceKey = entry.Key, SourceEdit = entry.Patch, SourceDocumentSha256 = entry.DocumentSha256 };
    }
}

/// <summary>候補収集と採番の成果一式</summary>
/// <param name="NumberedByTree">構文木ごとの採番済み候補</param>
/// <param name="Mutants">採番順の全変異の素性</param>
/// <param name="StaticTypesByTree">構文木ごとの static 初期化文脈の対応</param>
public sealed record CollectedMutations(
    IReadOnlyDictionary<SyntaxTree, IReadOnlyList<(int Id, MutationCandidate Candidate)>> NumberedByTree,
    IReadOnlyList<Mutant> Mutants,
    IReadOnlyDictionary<SyntaxTree, IReadOnlyDictionary<string, string>> StaticTypesByTree
)
{
    /// <summary>高速経路で意味を保てず、単体で実行する候補。ID は高速経路と重ならない</summary>
    public IReadOnlyList<Mutant> SourceOnly { get; init; } = [];
}
