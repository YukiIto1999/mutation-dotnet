using System.Globalization;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceBuilds
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompilerBranch>> ProbeAsync(
        string binlogPath,
        CscInvocation sut,
        IReadOnlyList<Mutant> mutants,
        string? emitDirectory,
        Action probed,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var (site, reason) = CompilerBranches.Locate(binlogPath, sut);
        if (site is null)
        {
            return Unavailable(mutants, reason);
        }

        if (!File.Exists(CompilerProbes.Assembly))
        {
            return Unavailable(mutants, $"compiler の検査器が配置に無い: {CompilerProbes.Assembly}");
        }

        using var client = CompilerProbeClient.Start(CompilerProbes.Assembly, Path.GetDirectoryName(site.Compiler)!);
        if (client is null)
        {
            return Unavailable(mutants, "compiler の検査器を起動できない");
        }

        var opened = await client.SendAsync(new ProbeRequest(site.Directory, site.Invocation.Arguments, null), timeout, cancellation).ConfigureAwait(false);
        if (opened.Failure is { } failure)
        {
            return Unavailable(mutants, $"compiler の検査器: {failure}");
        }

        var results = new CompilerBranch[mutants.Count];
        for (var i = 0; i < mutants.Count; i++)
        {
            var emit = emitDirectory is null ? null : Path.Combine(emitDirectory, mutants[i].Id.Value.ToString(CultureInfo.InvariantCulture));
            results[i] = await ProbeAsync(client, site, mutants[i], emit, timeout, cancellation).ConfigureAwait(false);
            probed();
        }

        return results;
    }

    /// <summary>変異一件の編集の検査と判定</summary>
    private static async Task<CompilerBranch> ProbeAsync(
        CompilerProbeClient client,
        CompilerSite site,
        Mutant mutant,
        string? emit,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        if (mutant is not { SourceEdit: { } patch, SourceDocumentSha256: { } sha })
        {
            return new CompilerBranch.Unavailable("source の編集として表せない");
        }

        var document = Path.GetFullPath(mutant.FilePath);
        if (CompilerBranches.Unbranchable(site, document) is { } unbranchable)
        {
            return new CompilerBranch.Unavailable(unbranchable);
        }

        var edit = new ProbeEdit(document, sha, patch.Start, patch.Length, patch.Text);
        var response = await client.SendAsync(new ProbeRequest(null, null, edit, emit), timeout, cancellation).ConfigureAwait(false);
        return CompilerProbes.Judge(response);
    }

    /// <summary>全ての変異を同じ理由で確定できない結果</summary>
    private static CompilerBranch[] Unavailable(IReadOnlyList<Mutant> mutants, string reason) =>
        [.. mutants.Select(_ => (CompilerBranch)new CompilerBranch.Unavailable(reason))];
}
