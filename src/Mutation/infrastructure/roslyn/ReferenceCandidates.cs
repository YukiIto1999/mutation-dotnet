using Microsoft.CodeAnalysis;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>演算子が生成した候補一件についての schemata の注入可否と単体の source 編集</summary>
/// <param name="Candidate">文脈への正規化の前の候補</param>
/// <param name="Document">候補を含む文書</param>
/// <param name="SchemataExclusion">schemata が注入しない理由(注入するなら不在)</param>
/// <param name="Rendering">単体の source 編集か表せなかった理由</param>
public sealed record ReferenceCandidate(
    MutationCandidate Candidate,
    SourceDocument Document,
    string? SchemataExclusion,
    SourceRendering Rendering
)
{
    /// <summary>単体変異の鍵(編集で表せないか文書の識別がなければ不在)</summary>
    public string? Key =>
        Document.Sha256 is { } sha256 && Rendering is SourceRendering.Rendered rendered
            ? ReferenceKeys.Of(
                Document.RelativePath,
                sha256,
                Candidate.OperatorName,
                rendered.Patch
            )
            : null;
}

/// <summary>
/// 基準経路が実行する候補の列挙
/// 対象は演算子の全候補(schemata の禁則による除外なし)
/// </summary>
/// <remarks>
/// schemata が定数要求文脈や式木で注入しない候補も単体の source 編集では元の build がそのまま compile するので母集団に保持
/// 選別方針(glob・演算子・呼び出し名・変更行)は適用外
/// 走行によっては build が拒否する編集を同じ振る舞いの別の書き方へ変更
/// どちらの鍵でも再現できるよう両方の書き方を併記
/// </remarks>
public static class ReferenceCandidates
{
    /// <summary>対象の文書からの全候補の列挙(文書順と演算子順)</summary>
    /// <param name="target">build の csc 引数から再構築した対象のコンパイル</param>
    /// <param name="documents">
    /// 変異させてよい文書の絶対 path の集合
    /// 複写した source の外にある生成物を除くために使用
    /// </param>
    /// <param name="projectDirectory">相対 path の基点にする対象 project の directory</param>
    /// <param name="operators">明示した演算子の名前の列</param>
    /// <returns>候補の列</returns>
    public static IReadOnlyList<ReferenceCandidate> Enumerate(
        LoadedTarget target,
        IReadOnlySet<string> documents,
        string projectDirectory,
        IReadOnlyList<string>? operators = null
    )
    {
        var selected = CandidateCollector.OperatorsFor(operators);
        return target
            .SourceTrees.Where(tree => documents.Contains(Path.GetFullPath(tree.FilePath)))
            .AsParallel()
            .AsOrdered()
            .SelectMany(tree =>
                InDocument(
                    tree,
                    target.OriginalCompilation.GetSemanticModel(tree),
                    projectDirectory,
                    selected
                )
            )
            .ToList();
    }

    /// <summary>一文書の全 node と全演算子からの候補の列挙</summary>
    private static List<ReferenceCandidate> InDocument(
        SyntaxTree tree,
        SemanticModel model,
        string projectDirectory,
        IReadOnlyList<IMutationOperator> operators
    )
    {
        var document = SourceDocument.Read(tree, projectDirectory);
        return tree.GetRoot()
            .DescendantNodesAndSelf()
            .SelectMany(node => operators.SelectMany(o => o.Candidates(node, model)))
            .SelectMany(candidate =>
                Forms(candidate, document, CandidateCollector.SchemataExclusion(candidate, model))
            )
            .ToList();
    }

    /// <summary>
    /// 候補一件についての演算子の編集
    /// 別の書き方があればその編集も対象
    /// </summary>
    private static IEnumerable<ReferenceCandidate> Forms(
        MutationCandidate candidate,
        SourceDocument document,
        string? exclusion
    )
    {
        yield return new ReferenceCandidate(
            candidate,
            document,
            exclusion,
            SourceEdits.Render(candidate)
        );
        if (SourceEdits.Rephrase(candidate, out _) is { } patch)
        {
            yield return new ReferenceCandidate(
                candidate,
                document,
                exclusion,
                new SourceRendering.Rendered(patch)
            );
        }
    }
}
