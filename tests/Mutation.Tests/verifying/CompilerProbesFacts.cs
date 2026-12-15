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

    /// <summary>警告から昇格した null 参照の error</summary>
    private static readonly ProbeDiagnostic Promoted = new("CS8602", 12, 9, "Dereference of a possibly null reference.", false);

    /// <summary>既定の重大度が Error の型の不一致</summary>
    private static readonly ProbeDiagnostic Mismatch = new("CS0029", 14, 16, "Cannot implicitly convert type 'string' to 'int'", true);

    /// <summary>既定で Error の診断は、抑止器と source の記述に関係なく拒否とする</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Default_errors_reject_the_edit()
    {
        var branch = CompilerProbes.Judge(Document, Ids("CS0029"), new ProbeResponse(null, Original: [], Edited: [Mismatch], Mentioned: ["CS0029"]));

        await Assert.That(branch).IsTypeOf<CompilerBranch.Rejected>();
        await Assert.That(((CompilerBranch.Rejected)branch).Detail).IsEqualTo($"{Document}(14,16): error CS0029: Cannot implicitly convert type 'string' to 'int'");
    }

    /// <summary>昇格した error は、抑止器が外さず source に ID が現れなければ拒否とする</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Promoted_errors_nothing_can_suppress_reject_the_edit()
    {
        var branch = CompilerProbes.Judge(Document, Ids("CS8509"), new ProbeResponse(null, Original: [], Edited: [Promoted], Mentioned: []));

        await Assert.That(branch).IsTypeOf<CompilerBranch.Rejected>();
        await Assert.That(((CompilerBranch.Rejected)branch).Detail).Contains("error CS8602");
    }

    /// <summary>抑止器か属性で外れ得る昇格した error、編集前からの error、検査器の失敗では拒否を確定しない</summary>
    /// <param name="suppressible">対象の抑止器が外し得る ID</param>
    /// <param name="original">編集前の文書の error の ID</param>
    /// <param name="mentioned">source の本文に現れる ID</param>
    /// <param name="failure">検査器の失敗</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("CS8602", "", "", null)]
    [Arguments("", "", "CS8602", null)]
    [Arguments("", "CS0103", "", null)]
    [Arguments("", "", "", "Roslyn を読み込めない")]
    public async Task Removable_or_unverifiable_errors_leave_the_edit_to_the_build(string suppressible, string original, string mentioned, string? failure)
    {
        var response = new ProbeResponse(
            failure,
            Original: original.Length == 0 ? [] : [Promoted with { Id = original, DefaultError = true }],
            Edited: [Promoted],
            Mentioned: mentioned.Length == 0 ? [] : [mentioned]
        );

        var branch = CompilerProbes.Judge(Document, Ids(suppressible), response);

        await Assert.That(branch).IsTypeOf<CompilerBranch.Unavailable>();
    }

    /// <summary>空文字を空集合とする ID の集合</summary>
    private static HashSet<string> Ids(string id) => id.Length == 0 ? [] : [id];
}
