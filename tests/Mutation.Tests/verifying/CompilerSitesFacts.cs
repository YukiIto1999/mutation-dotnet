using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>編集した文書を compiler の検査器に任せられる条件の検査</summary>
public sealed partial class CompilerSitesFacts
{
    /// <summary>対象の project の directory</summary>
    private static readonly string Directory = Path.Combine(Path.GetTempPath(), "site-fixture");

    /// <summary>csc に渡した source の絶対 path</summary>
    private static readonly string Source = Path.Combine(Directory, "domain", "Result.cs");

    /// <summary>
    /// 対象の csc の記録
    /// その source の file 名を受け取った task の記録
    /// </summary>
    private static readonly CompilerSite Site = new(
        "/sdk/Roslyn/bincore/csc.dll",
        new CscInvocation(
            Path.Combine(Directory, "Target.csproj"),
            ["/noconfig", "/out:obj/Target.dll", "domain/Result.cs"],
            Path.Combine(Directory, "obj", "Target.dll")
        ),
        new HashSet<string>(StringComparer.Ordinal) { Source },
        new Dictionary<string, string>(StringComparer.Ordinal) { ["Generated.cs"] = "CodeGen" }
    );

    /// <summary>csc の source に無い文書と他の task が file 名を受け取った文書は検査器に任せないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Documents_read_outside_the_compiler_are_not_probed()
    {
        var generated = Path.Combine(Directory, "Generated.cs");
        var reading = Site with
        {
            Sources = new HashSet<string>(StringComparer.Ordinal) { Source, generated },
        };

        await Assert.That(CompilerSites.Unprobeable(Site, Source)).IsNull();
        await Assert
            .That(CompilerSites.Unprobeable(Site, Path.Combine(Directory, "Other.cs")))
            .IsNotNull();
        await Assert.That(CompilerSites.Unprobeable(reading, generated)).Contains("CodeGen");
    }
}
