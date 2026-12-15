using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>元の build の csc を分岐させた結果から compile の失敗を確定する条件の検査</summary>
public sealed class CompilerBranchesFacts
{
    /// <summary>分岐した project の directory</summary>
    private static readonly string Directory = Path.Combine(Path.GetTempPath(), "branch-fixture");

    /// <summary>csc に渡した source の絶対 path</summary>
    private static readonly string Source = Path.Combine(Directory, "domain", "Result.cs");

    /// <summary>対象の csc と、その source の file 名を受け取った task のない分岐の場所</summary>
    private static readonly CompilerSite Site = new(
        "/sdk/Roslyn/bincore/csc.dll",
        new CscInvocation(Path.Combine(Directory, "Target.csproj"), ["/noconfig", "/out:obj/Target.dll", "domain/Result.cs"], Path.Combine(Directory, "obj", "Target.dll")),
        new HashSet<string>(StringComparer.Ordinal) { Source },
        new Dictionary<string, string>(StringComparer.Ordinal) { ["Generated.cs"] = "CodeGen" }
    );

    /// <summary>source の行を指す error だけで終了コード 1 なら、analyzer の error も含めて拒否とする</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Located_errors_in_compiled_sources_reject_the_edit()
    {
        var output = $"{Source}(12,9): error CS0161: 'Result.Ok()': not all code paths return a value\n"
            + $"{Source}(14,5): warning CS8602: Dereference of a possibly null reference.\n"
            + $"{Source}(20,1): error S1172: Remove this unused method parameter 'value'.\n";

        var branch = CompilerBranches.Judge(Site, Exit(1, output));

        await Assert.That(branch).IsTypeOf<CompilerBranch.Rejected>();
        var detail = ((CompilerBranch.Rejected)branch).Detail;
        await Assert.That(detail).Contains("CS0161");
        await Assert.That(detail).Contains("S1172");
        await Assert.That(detail).DoesNotContain("CS8602");
    }

    /// <summary>位置の無い error、source でない file の error、error の無い失敗は、拒否を確定せず通常の build に戻す</summary>
    /// <param name="output">csc の出力</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("CSC : error CS8785: Generator 'G' failed to generate source.")]
    [Arguments("error CS0006: Metadata file '/packs/Absent.dll' could not be found")]
    [Arguments("/elsewhere/obj/G/Generated.g.cs(3,1): error CS0029: Cannot implicitly convert type 'int' to 'string'")]
    [Arguments("/elsewhere/domain/Result.cs(3,1): error CS0029: Cannot implicitly convert type 'int' to 'string'")]
    public async Task Errors_outside_compiled_source_lines_leave_the_edit_to_the_sdk_build(string output)
    {
        var located = $"{Source}(12,9): error CS0161: 'Result.Ok()': not all code paths return a value\n";

        await Assert.That(CompilerBranches.Judge(Site, Exit(1, located + output))).IsTypeOf<CompilerBranch.Unavailable>();
    }

    /// <summary>受け入れた編集は compile の結果を確定せず、期限切れや他の終了コードや集めきれない error は確かめられない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_a_complete_failing_output_can_reject()
    {
        var located = $"{Source}(12,9): error CS0161: 'Result.Ok()': not all code paths return a value";

        await Assert.That(CompilerBranches.Judge(Site, Exit(0, ""))).IsTypeOf<CompilerBranch.Compiled>();
        await Assert.That(CompilerBranches.Judge(Site, Exit(2, located))).IsTypeOf<CompilerBranch.Unavailable>();
        await Assert.That(CompilerBranches.Judge(Site, new ChildExit(1, false, false, null, located, 1))).IsTypeOf<CompilerBranch.Unavailable>();
        await Assert.That(CompilerBranches.Judge(Site, new ChildExit(null, true, false, null, located, 1))).IsTypeOf<CompilerBranch.Unavailable>();
    }

    /// <summary>抑止の info 行で末尾が切れても、前に出た error を全て集めていれば拒否できること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_error_before_a_long_suppression_report_still_rejects()
    {
        var located = $"{Source}(12,9): error CS0161: 'Result.Ok()': not all code paths return a value\n";
        var suppressions = string.Concat(Enumerable.Repeat($"{Source}(3,1): info SP0001: Diagnostic 'CS8509' was programmatically suppressed.\n", 200));
        var output = located + suppressions;

        var branch = CompilerBranches.Judge(Site, new ChildExit(1, false, false, null, output[^ChildProcesses.TailLength..], 1, Errors(output)));

        await Assert.That(output.Length).IsGreaterThan(ChildProcesses.TailLength);
        await Assert.That(branch).IsTypeOf<CompilerBranch.Rejected>();
    }

    /// <summary>csc の source に無い文書と、他の task が file 名を受け取った文書は分岐しない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Documents_read_outside_the_compiler_are_not_branched()
    {
        var generated = Path.Combine(Directory, "Generated.cs");
        var reading = Site with { Sources = new HashSet<string>(StringComparer.Ordinal) { Source, generated } };

        await Assert.That(CompilerBranches.Unbranchable(Site, Source)).IsNull();
        await Assert.That(CompilerBranches.Unbranchable(Site, Path.Combine(Directory, "Other.cs"))).IsNotNull();
        await Assert.That(CompilerBranches.Unbranchable(reading, generated)).Contains("CodeGen");
    }

    /// <summary>終了コードと出力を持ち、error の行を全て集めた csc の終わり方</summary>
    private static ChildExit Exit(int code, string output) => new(code, false, false, null, output, 1, Errors(output));

    /// <summary>出力から集めた error の行</summary>
    private static string[] Errors(string output) => output.Split('\n').Where(CompilerBranches.IsError).ToArray();
}
