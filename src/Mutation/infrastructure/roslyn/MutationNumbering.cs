using Mutation.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>変異候補の収集と、schemata の連番の割り当て</summary>
public static class MutationNumbering
{
    /// <summary>選別方針に沿った全構文木からの候補の収集と採番</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <returns>採番済みの候補と変異の素性の一式</returns>
    public static CollectedMutations Collect(LoadedTarget target, MutationPolicy policy)
    {
        var baseDirectory = target.Arguments.BaseDirectory ?? Path.GetDirectoryName(target.OriginalOutputPath) ?? ".";
        var operators = CandidateCollector.OperatorsFor(policy.Operators);
        var ordinary = target.OriginalCompilation.WithOptions(target.Arguments.CompilationOptions);
        var collected = target
            .SourceTrees.AsParallel()
            .AsOrdered()
            .Select(tree =>
            {
                var root = tree.GetRoot();
                var model = target.OriginalCompilation.GetSemanticModel(tree);
                var relative = Path.GetRelativePath(baseDirectory, tree.FilePath);
                var source = new List<MutationCandidate>();
                var candidates = policy.IncludesFile(tree.FilePath, relative)
                    ? CandidateCollector.Collect(root, model, operators, policy, source)
                    : [];
                var (fastRows, sourceRows) = Partition(candidates, source, ordinary, tree, baseDirectory);
                return (
                    Tree: tree,
                    Candidates: fastRows,
                    Source: sourceRows,
                    StaticTypes: StaticInitializerIndex.Build(root, model)
                );
            })
            .ToList();
        var mutants = new List<Mutant>();
        var numberedByTree = new Dictionary<SyntaxTree, IReadOnlyList<(int, MutationCandidate)>>();
        var nextId = 0;
        foreach (var (tree, candidates, _, _) in collected)
        {
            var numbered = new List<(int, MutationCandidate)>();
            foreach (var (candidate, key) in candidates)
            {
                var id = nextId++;
                numbered.Add((id, candidate));
                mutants.Add(ToMutant(id, candidate, tree) with { ReferenceKey = key });
            }

            numberedByTree[tree] = numbered;
        }

        var sourceOnly = new List<Mutant>();
        foreach (var (tree, _, candidates, _) in collected)
        {
            foreach (var (candidate, key) in candidates)
            {
                sourceOnly.Add(ToMutant(nextId++, candidate, tree) with { ReferenceKey = key });
            }
        }

        return new CollectedMutations(numberedByTree, mutants, collected.ToDictionary(c => c.Tree, c => c.StaticTypes)) { SourceOnly = sourceOnly };
    }

    /// <summary>単体編集のコンパイラ診断を踏まえた実行経路の選別</summary>
    /// <param name="candidates">schemata に注入可能な候補</param>
    /// <param name="source">構文の制約から単体ビルドする候補</param>
    /// <param name="ordinary">対象のコンパイラ設定を持つ元コンパイル</param>
    /// <param name="tree">元の文書</param>
    /// <param name="baseDirectory">文書を識別する相対パスの基点</param>
    /// <returns>実行経路ごとの候補と単体編集の鍵</returns>
    private static (List<(MutationCandidate, string?)> Fast, List<(MutationCandidate, string?)> Source) Partition(
        IReadOnlyList<MutationCandidate> candidates, List<MutationCandidate> source, CSharpCompilation ordinary, SyntaxTree tree, string baseDirectory)
    {
        var fastRows = new List<(MutationCandidate, string?)>(candidates.Count);
        var sourceRows = new List<(MutationCandidate, string?)>(source.Count);
        if (candidates.Count + source.Count == 0)
        {
            return (fastRows, sourceRows);
        }
        var document = SourceDocument.Read(tree, baseDirectory);
        foreach (var candidate in source)
        {
            sourceRows.Add((candidate, Identify(candidate, document, out _)));
        }
        foreach (var candidate in candidates)
        {
            var origin = candidate.Origin ?? candidate;
            var key = Identify(origin, document, out var edited);
            if (edited is null || HasSourceError(ordinary, tree, edited))
            {
                sourceRows.Add((origin, key));
            }
            else
            {
                fastRows.Add((candidate, key));
            }
        }
        return (fastRows, sourceRows);
    }

    /// <summary>元の候補の単体編集による識別</summary>
    /// <param name="candidate">正規化前の候補</param>
    /// <param name="document">元のソース文書</param>
    /// <param name="edited">同じ編集を適用した構文木</param>
    /// <returns>元のファイルと編集を照合できた場合の鍵</returns>
    private static string? Identify(MutationCandidate candidate, SourceDocument document, out SyntaxTree? edited)
    {
        var rendering = SourceEdits.Render(candidate, document.Tree, out edited);
        return document.Sha256 is { } sha && rendering is SourceRendering.Rendered rendered
            ? ReferenceKeys.Of(document.RelativePath, sha, candidate.OperatorName, rendered.Patch)
            : null;
    }

    /// <summary>対象のコンパイラ設定で単体編集を通常の SDK ビルドへ回すべきソース診断の有無</summary>
    /// <param name="ordinary">schemata 用の警告抑制を使わない元コンパイル</param>
    /// <param name="tree">編集前の文書</param>
    /// <param name="edited">単体編集後の文書</param>
    /// <returns>再構築したコンパイルがソースのエラーを報告した場合は真</returns>
    private static bool HasSourceError(CSharpCompilation ordinary, SyntaxTree tree, SyntaxTree edited) =>
        ordinary.ReplaceSyntaxTree(tree, edited).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && d.Location.IsInSource);

    /// <summary>候補から報告用の変異の素性への写像。断片は 200 字で切る</summary>
    private static Mutant ToMutant(int id, MutationCandidate candidate, SyntaxTree tree)
    {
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
        );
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
