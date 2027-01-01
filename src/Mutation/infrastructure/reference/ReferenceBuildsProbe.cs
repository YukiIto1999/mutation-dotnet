using System.Globalization;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceBuilds
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
        ProbeSubject subject,
        IReadOnlyList<Mutant> mutants,
        string emitDirectory,
        Action<Mutant, ProbeOutcome> probed,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        if (Opening(subject).IsFailed(out var unopened, out var opening))
        {
            return Unavailable(mutants, unopened.Failure);
        }

        if (!File.Exists(CompilerProbes.Assembly))
        {
            return Unavailable(
                mutants,
                $"compiler の検査器が配置に無い: {CompilerProbes.Assembly}"
            );
        }

        using var client = CompilerProbeClient.Start(
            CompilerProbes.Assembly,
            opening.Site.Compiler
        );
        if (client is null)
        {
            return Unavailable(mutants, "compiler の検査器を起動できない");
        }

        var opened = await client
            .SendAsync(new ProbeRequest(Open: opening.Setup), timeout, cancellation)
            .ConfigureAwait(false);
        if (opened.Failure is { } failure)
        {
            return Unavailable(mutants, $"compiler の検査器: {failure}");
        }

        var results = new ProbeOutcome[mutants.Count];
        for (var i = 0; i < mutants.Count; i++)
        {
            var emit = Path.Combine(
                emitDirectory,
                mutants[i].Id.Value.ToString(CultureInfo.InvariantCulture)
            );
            results[i] = Edit(opening.Site, mutants[i]).IsFailed(out var unprobeable, out var edit)
                ? new ProbeOutcome.Unavailable(unprobeable.Failure)
                : CompilerProbes.Judge(
                    await client
                        .SendAsync(
                            new ProbeRequest(Check: new ProbeCheck(edit, emit)),
                            timeout,
                            cancellation
                        )
                        .ConfigureAwait(false)
                );
            probed(mutants[i], results[i]);
        }

        return results;
    }

    /// <summary>検査器に開かせる build の組み立て</summary>
    /// <returns>対象の csc の場所と開く build(場所を特定できなければ理由)</returns>
    private static Result<(CompilerSite Site, ProbeSetup Setup), string> Opening(
        ProbeSubject subject
    )
    {
        if (ReferenceCompilerErrors.Read(subject.BinlogPath) is not { } log)
        {
            return Result.Failed("元の build の binlog を読めない");
        }

        if (BinlogCompilations.Read(subject.BinlogPath).IsFailed(out var unreadable, out var build))
        {
            return Result.Failed(unreadable.Failure.ToString());
        }

        if (CompilerSites.Locate(log, subject.Sut).IsFailed(out var missing, out var site))
        {
            return missing;
        }

        return
            ProbeSetups.Read(
                build,
                site,
                subject.TestProject,
                Path.GetDirectoryName(subject.TestAssembly)!,
                new AssemblyRewrites(log)
            )
                is { } setup
            ? Result.Succeeded((site, setup))
            : Result.Failed("対象の csc が build の compile の記録に無い");
    }

    /// <summary>検査器に調べさせる変異一件の編集(調べさせられなければ理由)</summary>
    private static Result<ProbeEdit, string> Edit(CompilerSite site, Mutant mutant)
    {
        if (mutant is not { SourceEdit: { } patch, SourceDocumentSha256: { } sha })
        {
            return Result.Failed("source の編集として表せない");
        }

        var document = Path.GetFullPath(mutant.FilePath);
        return CompilerSites.Unprobeable(site, document) is { } unprobeable
            ? Result.Failed(unprobeable)
            : Result.Succeeded(new ProbeEdit(document, sha, patch.Start, patch.Length, patch.Text));
    }

    /// <summary>全ての変異を同じ理由で確定できない結果</summary>
    private static ProbeOutcome[] Unavailable(IReadOnlyList<Mutant> mutants, string reason) =>
        [.. mutants.Select(_ => (ProbeOutcome)new ProbeOutcome.Unavailable(reason))];
}
