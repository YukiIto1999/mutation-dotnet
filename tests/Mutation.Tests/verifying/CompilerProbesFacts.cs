using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>compiler の検査器の応答から compile の失敗を確定する条件の検査</summary>
public sealed class CompilerProbesFacts
{
    /// <summary>編集した文書の絶対 path</summary>
    private const string Document = "/repo/domain/Result.cs";

    /// <summary>既定の重大度が Error の型の不一致</summary>
    private static readonly ProbeDiagnostic Mismatch = new(
        "CS0029",
        Document,
        14,
        16,
        "Cannot implicitly convert type 'string' to 'int'"
    );

    /// <summary>検査器が返した error は拒否とし csc と同じ形の行を証拠に残すことの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Reported_errors_reject_the_edit()
    {
        var branch = CompilerProbes.Judge(
            new ProbeResponse(null, Errors: [Mismatch], Scope: "edit")
        );

        await Assert.That(branch).IsTypeOf<ProbeOutcome.Rejected>();
        await Assert
            .That(((ProbeOutcome.Rejected)branch).Detail)
            .IsEqualTo(
                $"{Document}(14,16): error CS0029: Cannot implicitly convert type 'string' to 'int'"
            );
    }

    /// <summary>位置の無い error も csc が project の診断に使う形で証拠に残すことの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Errors_without_a_document_are_reported_in_the_csc_project_form()
    {
        var missing = new ProbeDiagnostic(
            "CS0006",
            null,
            0,
            0,
            "Metadata file '/repo/obj/Lib.dll' could not be found"
        );

        var branch = CompilerProbes.Judge(
            new ProbeResponse(null, Errors: [missing], Scope: "compilation")
        );

        await Assert
            .That(((ProbeOutcome.Rejected)branch).Detail)
            .IsEqualTo("CSC : error CS0006: Metadata file '/repo/obj/Lib.dll' could not be found");
    }

    /// <summary>受け入れた編集の assembly を書けなかったときに検査器の理由(無ければ書かなかったこと)を source build へ回す理由として残すこと</summary>
    /// <param name="emitFailure">検査器が返した書けなかった理由</param>
    /// <param name="incomplete">source build へ回す理由</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("PE の書き込みが拒否された", "PE の書き込みが拒否された")]
    [Arguments(null, "検査器が変異の assembly を書いていない")]
    public async Task Accepted_edits_without_outputs_keep_the_reason_they_go_to_the_build(
        string? emitFailure,
        string incomplete
    )
    {
        var branch = CompilerProbes.Judge(
            new ProbeResponse(null, Errors: [], Scope: "edit", EmitFailure: emitFailure)
        );

        await Assert.That(branch).IsEqualTo(new ProbeOutcome.Accepted(incomplete));
    }

    /// <summary>検査器の失敗では拒否を確定しないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Probe_failures_leave_the_edit_to_the_build()
    {
        var branch = CompilerProbes.Judge(new ProbeResponse("Roslyn を読み込めない"));

        await Assert.That(branch).IsTypeOf<ProbeOutcome.Unavailable>();
    }
}
