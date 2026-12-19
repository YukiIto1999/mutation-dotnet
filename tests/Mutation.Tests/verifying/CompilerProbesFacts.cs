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
    private static readonly ProbeDiagnostic Mismatch = new("CS0029", Document, 14, 16, "Cannot implicitly convert type 'string' to 'int'");

    /// <summary>検査器が返した error は拒否とし、csc と同じ形の行を証拠に残す</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Reported_errors_reject_the_edit()
    {
        var branch = CompilerProbes.Judge(new ProbeResponse(null, Errors: [Mismatch], Scope: "edit"));

        await Assert.That(branch).IsTypeOf<CompilerBranch.Rejected>();
        await Assert.That(((CompilerBranch.Rejected)branch).Detail).IsEqualTo($"{Document}(14,16): error CS0029: Cannot implicitly convert type 'string' to 'int'");
    }

    /// <summary>検査器の失敗では拒否を確定しない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Probe_failures_leave_the_edit_to_the_build()
    {
        var branch = CompilerProbes.Judge(new ProbeResponse("Roslyn を読み込めない"));

        await Assert.That(branch).IsTypeOf<CompilerBranch.Unavailable>();
    }
}
