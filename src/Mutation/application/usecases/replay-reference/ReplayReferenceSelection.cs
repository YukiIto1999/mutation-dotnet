using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>
    /// 候補を列挙する作業領域の文書
    /// 選んだ文書があればその一件(無ければ複写した全 file)
    /// </summary>
    /// <param name="request">操作の入力</param>
    /// <param name="layout">作業領域の配置</param>
    /// <returns>列挙する文書の集合か選んだ文書を複写していない場合の選択の失敗</returns>
    private static Result<IReadOnlySet<string>, ReferenceFailure> SelectedDocuments(
        ReferenceRequest request,
        ReferenceLayout layout
    )
    {
        if (request.SelectedDocument is not { } document)
        {
            return Result.Succeeded(layout.WorkspaceFiles);
        }

        if (CopiedDocument(layout, document).IsFailed(out var uncopied, out var path))
        {
            return uncopied;
        }

        return Result.Succeeded<IReadOnlySet<string>>(
            new HashSet<string>(StringComparer.Ordinal) { path }
        );
    }

    /// <summary>選んだ文書と演算子の和について元の build の compile から一度だけ列挙した候補による各変異の選択</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="baseline">元の build の成果</param>
    /// <param name="members">候補群</param>
    /// <returns>members と同じ順に並べた各変異の結果(選んだ候補かその変異だけの選択の失敗)</returns>
    private Result<ReferenceMutant, ReferenceFailure>[] SelectMembers(
        ReferenceLayout layout,
        ReferenceBuild baseline,
        IReadOnlyList<CohortMember> members
    )
    {
        var copied = members.Select(member => CopiedDocument(layout, member.Document)).ToArray();
        var documents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in copied)
        {
            if (!document.IsFailed(out _, out var path))
            {
                documents.Add(path);
            }
        }

        var operators = members
            .Select(member => member.OperatorName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        IReadOnlyList<ReferenceMutant> candidates =
            documents.Count == 0 ? [] : mutants.Enumerate(baseline.Sut, documents, operators);
        var keyed = new Dictionary<string, ReferenceMutant>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (candidate.Key is { } key)
            {
                keyed.TryAdd(key, candidate);
            }
        }

        var selected = new Result<ReferenceMutant, ReferenceFailure>[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            selected[i] = copied[i].IsFailed(out var uncopied, out var path)
                ? uncopied
                : Matched(keyed, members[i], path);
        }

        return selected;
    }

    /// <summary>候補群の一件に鍵・文書・演算子が全て一致する候補</summary>
    /// <param name="keyed">鍵から候補への対応</param>
    /// <param name="member">候補群の一件</param>
    /// <param name="path">その一件の文書の作業領域での path</param>
    /// <returns>一致した候補か選択した候補が現在の source に無い場合の失敗</returns>
    private static Result<ReferenceMutant, ReferenceFailure> Matched(
        Dictionary<string, ReferenceMutant> keyed,
        CohortMember member,
        string path
    ) =>
        keyed.GetValueOrDefault(member.Key) is { } mutant
        && mutant.DocumentPath == path
        && StringComparer.OrdinalIgnoreCase.Equals(member.OperatorName, mutant.OperatorName)
            ? Result.Succeeded(mutant)
            : Result.Failed(
                new ReferenceFailure("select", $"鍵 {member.Key} の候補が現在の source に無い")
            );

    /// <summary>集約走行で選ばれた文書の作業領域での絶対 path</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="document">元の文書の絶対 path</param>
    /// <returns>写した通常の file の作業領域での path か複写していない場合の選択の失敗</returns>
    private static Result<string, ReferenceFailure> CopiedDocument(
        ReferenceLayout layout,
        string document
    )
    {
        var relative = Path.GetRelativePath(layout.Base, document);
        return layout.Files.Contains(relative, StringComparer.Ordinal)
            ? Result.Succeeded(layout.ToWorkspace(document))
            : Result.Failed(
                new ReferenceFailure(
                    "select",
                    $"単体変異の文書を作業領域に複写できていない: {relative}"
                )
            );
    }
}
