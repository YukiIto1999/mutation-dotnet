using System.Collections.Immutable;
using System.Globalization;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された build のうち、対象の csc と、編集で出力が変わり得るほかの csc</summary>
/// <remarks>
/// 編集はまず対象の compilation で調べる。受け入れて出力したら、同じ編集で入力が変わるほかの compilation を csc の起動の順に作り直す。
/// 入力が変わるのは、編集した文書を source に持つか、参照用の形が変わった assembly を参照する compilation である。
/// 参照がどの csc の出力かは、記録された出力の file と内容が一致することで決める。path は build が写すので使わない。
/// 作り直すのは、テストの実行に届く csc だけである。届かない csc の拒否は、テストの project の build を失敗させない。
/// 変わる assembly を一つでも作れなければ、出力の組を返さずに理由を返す
/// </remarks>
internal sealed class ProbeBuild
{
    /// <summary>対象の csc</summary>
    private readonly ProbeCompile compile;

    /// <summary>対象の compilation</summary>
    private readonly ProbeSession target;

    /// <summary>テストの実行に届く、対象のほかの csc。起動の順</summary>
    private readonly ProbeDependentCompile[] dependents;

    /// <summary>テスト出力の file と csc の出力との対応。テスト出力を受け取っていなければ不在で、出力を書かない</summary>
    private readonly ProbeDeployment? deployment;

    /// <summary>記録された全ての csc の出力の内容</summary>
    private readonly HashSet<string> recorded;

    /// <summary>対象の参照用の形が変わると、作り直しを全ては追えない理由。追えれば不在</summary>
    private readonly string? obstacle;

    /// <summary>読んだ file の内容</summary>
    private readonly FileDigests digests = new();

    /// <summary>開いた対象と、ほかの csc の記録からの構築</summary>
    private ProbeBuild(ProbeCompile compile, ProbeSession target, ProbeRequest request)
    {
        this.compile = compile;
        this.target = target;
        obstacle = request.Obstacle;
        ProbeDependentCompile[] others = [.. (request.Dependents ?? []).Select(dependent => new ProbeDependentCompile(dependent))];
        ProbeCompile[] all = [compile, .. others.Select(dependent => dependent.Compile)];
        recorded = all.SelectMany(one => one.Outputs).Select(digests.Of).OfType<string>().ToHashSet(StringComparer.Ordinal);
        deployment = request.TestOutput is { } output ? new ProbeDeployment(output, all, digests) : null;
        dependents = deployment is null ? [] : [.. others.Where(dependent => deployment.Reaches(dependent.Compile))];
    }

    /// <summary>対象の compilation の組み立てと、元の build の再現の確認。ほかの csc は要るまで開かない</summary>
    /// <param name="request">作業 directory と引数を持つ開く要求</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>開いた build と応答。開けなければ応答が理由を持つ</returns>
    internal static async Task<(ProbeBuild? Build, ProbeResponse Response)> OpenAsync(ProbeRequest request, CancellationToken cancellation)
    {
        if (request is not { Directory: { } directory, Arguments: { } arguments })
        {
            return (null, new ProbeResponse("compilation を開く要求は、作業 directory と引数を伴う"));
        }

        var compile = new ProbeCompile(directory, arguments);
        var (session, response) = await ProbeSession.OpenAsync(compile, cancellation).ConfigureAwait(false);
        return session is null ? (null, response)
            : (new ProbeBuild(compile, session, request), response);
    }

    /// <summary>一か所の編集を当てた build の error と、受け入れたときに変わる全ての assembly</summary>
    /// <param name="edit">文書と置き換え</param>
    /// <param name="emit">受け入れたときに出力を書く directory。書かなければ不在で、対象の compilation だけを調べる</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない error と調べた範囲と出力。調べられなければ理由</returns>
    internal async Task<ProbeResponse> CheckAsync(ProbeEdit edit, string? emit, CancellationToken cancellation)
    {
        var revision = await target.ReviseAsync(edit, ImmutableDictionary<string, ImmutableArray<byte>>.Empty, cancellation).ConfigureAwait(false);
        var scope = revision.Scoped ? "edit" : "compilation";
        if (revision.Compilation is not { } compilation)
        {
            return revision.Rejection is { } rejection ? new ProbeResponse(null, Errors: [rejection], Scope: scope) : new ProbeResponse(revision.Failure);
        }

        var accepted = new ProbeResponse(null, Errors: [], Scope: scope);
        if (emit is null)
        {
            return accepted;
        }

        if (deployment is not { } placement)
        {
            return accepted with { EmitFailure = "出力を書く要求は、開く要求でテスト出力の directory を受け取った build だけに出せる" };
        }

        var (written, failure) = target.Write(compilation, emit, cancellation);
        return written is null ? accepted with { EmitFailure = failure }
            : await FollowAsync(edit, emit, accepted, written, placement, cancellation).ConfigureAwait(false);
    }

    /// <summary>対象の出力に続く、ほかの compilation の作り直し</summary>
    private async Task<ProbeResponse> FollowAsync(
        ProbeEdit edit, string emit, ProbeResponse accepted, ProbeWritten written, ProbeDeployment placement, CancellationToken cancellation)
    {
        var document = Path.GetFullPath(edit.Document);
        var changed = new List<(ProbeCompile Compile, ProbeWritten Written)> { (compile, written) };
        foreach (var (dependent, index) in dependents.Select((dependent, index) => (dependent, index)))
        {
            var (references, unlinked) = Link(dependent.Compile, changed);
            if (unlinked is not null)
            {
                return accepted with { EmitFailure = $"{dependent.Project}: {unlinked}" };
            }

            var edited = dependent.Compile.Sources.Contains(document);
            if (references.Count == 0 && !edited)
            {
                continue;
            }

            var (session, unopened) = await dependent.SessionAsync(cancellation).ConfigureAwait(false);
            if (session is null)
            {
                return accepted with { EmitFailure = $"{dependent.Project}: {unopened}" };
            }

            var revision = await session.ReviseAsync(edited ? edit : null, references, cancellation).ConfigureAwait(false);
            if (revision.Compilation is not { } compilation)
            {
                return revision.Rejection is { } rejection ? new ProbeResponse(null, Errors: [rejection], Scope: "dependent")
                    : accepted with { EmitFailure = $"{dependent.Project}: {revision.Failure}" };
            }

            // file 名は target framework の違う compilation で重なるので、書く directory を分ける
            var (next, failure) = session.Write(compilation, Path.Combine(emit, "dependents", index.ToString(CultureInfo.InvariantCulture)), cancellation);
            if (next is null)
            {
                return accepted with { EmitFailure = $"{dependent.Project}: {failure}" };
            }

            if (next.AssemblyChanged)
            {
                changed.Add((dependent.Compile, next));
            }
        }

        if (written.ReferenceChanged && obstacle is not null)
        {
            return accepted with { EmitFailure = obstacle };
        }

        // 対象は最初に調べたので、対象の入力が後から変わったなら、書いた出力は編集後の build のものではない
        var (upstream, unknown) = Link(compile, changed.Skip(1));
        return upstream.Count > 0 || unknown is not null
            ? accepted with { EmitFailure = unknown ?? "対象が参照する project も編集した文書を source に持つ" }
            : Placed(accepted, changed, placement);
    }

    /// <summary>変わった assembly ごとの配備先を添えた応答</summary>
    private static ProbeResponse Placed(ProbeResponse accepted, List<(ProbeCompile Compile, ProbeWritten Written)> changed, ProbeDeployment placement)
    {
        var outputs = new List<ProbeOutput>(changed.Count);
        foreach (var (producer, written) in changed)
        {
            var (paths, failure) = placement.Of(producer, written.ReferenceChanged);
            if (failure is not null)
            {
                return accepted with { EmitFailure = failure };
            }

            outputs.Add(new ProbeOutput(written.Assembly, written.Symbols, paths));
        }

        return outputs[0].Deployed.Count == 0
            ? accepted with { EmitFailure = "対象の assembly がテスト出力に無い" }
            : accepted with { Outputs = outputs };
    }

    /// <summary>変わった assembly を指す入力の特定</summary>
    /// <param name="consumer">入力を調べる csc</param>
    /// <param name="changed">変わった assembly を書いた csc と、書いた内容</param>
    /// <returns>参照の path から差し替える内容への対応。差し替えても作り直せない入力があれば理由</returns>
    private (Dictionary<string, ImmutableArray<byte>> References, string? Failure) Link(
        ProbeCompile consumer, IEnumerable<(ProbeCompile Compile, ProbeWritten Written)> changed)
    {
        var replaced = new Dictionary<string, ImmutableArray<byte>>(StringComparer.Ordinal);
        foreach (var (producer, written) in changed)
        {
            var output = producer.Output!;
            var assembly = digests.Of(output);
            var reference = producer.Parsed.OutputRefFilePath is { } path ? digests.Of(path) : null;
            var own = new[] { assembly, reference }.OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (consumer.Consumes(digests, own) is { } input)
            {
                return (replaced, $"変わる assembly '{Path.GetFileName(output)}' を、参照でない入力 '{input}' として読む");
            }

            if (!written.ReferenceChanged)
            {
                continue;
            }

            foreach (var (link, digest) in consumer.References(output, digests, own))
            {
                if (digest is null || !recorded.Contains(digest))
                {
                    return (replaced, $"参照 '{link}' が、記録された csc の出力と一致しない");
                }

                if (own.Contains(digest))
                {
                    replaced[link] = digest == reference ? written.Images.Reference : written.Images.Assembly;
                }
            }
        }

        return (replaced, null);
    }

    /// <summary>対象のほかの csc 一つと、要るときに一度だけ開く compilation</summary>
    /// <param name="recorded">csc の記録</param>
    private sealed class ProbeDependentCompile(ProbeDependent recorded)
    {
        /// <summary>開いた compilation か、開けない理由。まだ開いていなければ不在</summary>
        private (ProbeSession? Session, string? Failure)? opened;

        /// <summary>project の file 名</summary>
        internal string Project { get; } = Path.GetFileName(recorded.Project);

        /// <summary>解釈した引数と入出力の file</summary>
        internal ProbeCompile Compile { get; } = new(Path.GetDirectoryName(recorded.Project)!, recorded.Arguments);

        /// <summary>compilation を開く。二度目からは最初の結果を返す</summary>
        /// <param name="cancellation">取り消しの要求</param>
        /// <returns>開いた compilation か、開けない理由</returns>
        internal async Task<(ProbeSession? Session, string? Failure)> SessionAsync(CancellationToken cancellation)
        {
            if (opened is not { } known)
            {
                if (recorded.Obstacle is { } reason)
                {
                    known = (null, reason);
                }
                else
                {
                    var (session, response) = await ProbeSession.OpenAsync(Compile, cancellation).ConfigureAwait(false);
                    known = (session, response.Failure);
                }

                opened = known;
            }

            return known;
        }
    }
}
