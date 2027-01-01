using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Task = System.Threading.Tasks.Task;

namespace Mutation.Tests;

public sealed partial class CompilerSitesFacts
{
    /// <summary>触れた target か task として記録するのは project の assembly を作る csc と file 名だけを使う task の外で source の file 名に触れた節点だけであること</summary>
    /// <param name="kind">CoreCompile の後に足す target の中身の種類</param>
    /// <param name="target">足す target の名前</param>
    /// <param name="reader">`Result.cs` に触れたと記録される表示(記録されなければ空)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("exec", "Generate", "Exec task")]
    [Arguments("message", "Lint", "Lint target")]
    [Arguments("property", "Pack", "Pack target")]
    [Arguments("other-csc", "Other", "Csc task")]
    [Arguments("hash", "Hash", "")]
    [Arguments("cache", "_GenerateCompileDependencyCache", "")]
    public async Task Only_nodes_outside_the_compiler_and_name_only_tasks_read_the_source(
        string kind,
        string target,
        string reader
    )
    {
        using var log = new SiteLog();
        log.Compile("CoreCompile", "obj/Target.dll");
        if (kind == "other-csc")
        {
            log.Compile(target, "obj/Other.dll");
        }
        else
        {
            log.Add(target, Node(kind));
        }

        var readers = Located(log).Readers;

        if (reader.Length == 0)
        {
            await Assert.That(readers).IsEmpty();
        }
        else
        {
            await Assert.That(readers["Result.cs"]).IsEqualTo(reader);
        }
    }

    /// <summary>file 名は path の区切りか文字列の端で挟まれたときだけ触れたと数えること</summary>
    /// <param name="text">target の message の本文</param>
    /// <param name="mentioned">`Result.cs` に触れたと数えるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("domain/Result.cs", true)]
    [Arguments("Result.cs", true)]
    [Arguments("Result.cs;Other", true)]
    [Arguments("MyResult.cs Result.cs", true)]
    [Arguments("Result.cs MyResult.cs", true)]
    [Arguments("MyResult.cs", false)]
    [Arguments("a_Result.cs", false)]
    [Arguments("x-Result.cs", false)]
    [Arguments("Result.csx", false)]
    [Arguments("Result.cs.bak", false)]
    public async Task A_file_name_counts_only_between_separators(string text, bool mentioned)
    {
        using var log = new SiteLog();
        log.Compile("CoreCompile", "obj/Target.dll");
        log.Add("Lint", new Message { Text = text });

        await Assert.That(Located(log).Readers.ContainsKey("Result.cs")).IsEqualTo(mentioned);
    }

    /// <summary>複数の target が触れたら最初に触れた target を記録すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_first_reader_is_kept()
    {
        using var log = new SiteLog();
        log.Compile("CoreCompile", "obj/Target.dll");
        log.Add("Lint", Node("message"));
        log.Add("Generate", Node("exec"));

        await Assert.That(Located(log).Readers["Result.cs"]).IsEqualTo("Lint target");
    }

    /// <summary>対象と同じ出力の csc がちょうど一つありその実行 file の dll があるときだけ場所を特定して source を project からの絶対 path にすること</summary>
    /// <param name="compilers">対象と同じ出力の csc の数(0 なら別の出力の csc だけを記録)</param>
    /// <param name="recorded">csc の task が記録した実行 file の名前</param>
    /// <param name="present">置いてある file の名前</param>
    /// <param name="located">場所を特定するか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(1, "csc", "csc.dll", true)]
    [Arguments(1, "csc.DLL", "csc.DLL", true)]
    [Arguments(1, "csc", "other.dll", false)]
    [Arguments(0, "csc", "csc.dll", false)]
    [Arguments(2, "csc", "csc.dll", false)]
    public async Task The_site_needs_exactly_one_matching_compiler_with_its_dll(
        int compilers,
        string recorded,
        string present,
        bool located
    )
    {
        using var log = new SiteLog(present);
        log.Compile("CoreCompile", compilers == 0 ? "obj/Other.dll" : "obj/Target.dll", recorded);
        log.Compile("CoreCompile", "obj/Target.dll", recorded, "Vbc");
        if (compilers == 2)
        {
            log.Compile("CoreCompile", "obj/Target.dll", recorded);
        }

        if (CompilerSites.Locate(log.Build, log.Sut).IsFailed(out var missing, out var site))
        {
            await Assert.That(located).IsFalse();
            await Assert.That(missing.Failure).IsNotEmpty();
            return;
        }

        await Assert.That(located).IsTrue();
        await Assert.That(site.Compiler).IsEqualTo(log.PathOf(present));
        await Assert
            .That(site.Sources)
            .IsEquivalentTo([log.PathOf("Other.cs"), log.PathOf("domain/Result.cs")]);
    }

    /// <summary>特定できるはずの対象の csc の場所</summary>
    private static CompilerSite Located(SiteLog log) =>
        CompilerSites.Locate(log.Build, log.Sut).IsFailed(out var missing, out var site)
            ? throw new InvalidOperationException(missing.Failure)
            : site;

    /// <summary>`domain/Result.cs` に触れる節点(種類別)</summary>
    /// <param name="kind">節点の種類</param>
    /// <returns>target に足す節点</returns>
    private static BaseNode Node(string kind) =>
        kind switch
        {
            "exec" => Chain(
                new LoggedTask { Name = "Exec" },
                new Parameter { Name = "Command" },
                new Item { Text = "dotnet format domain/Result.cs" }
            ),
            "message" => new Message { Text = "Linting domain/Result.cs" },
            "property" => new Property { Name = "PackFile", Value = "domain/Result.cs" },
            "hash" => Chain(
                new LoggedTask { Name = "Hash" },
                new Parameter { Name = "ItemsToHash" },
                new Item { Text = "domain/Result.cs" }
            ),
            _ => Chain(
                new AddItem { Name = "CoreCompileCache" },
                new Item { Text = "domain/Result.cs" }
            ),
        };

    /// <summary>節点を親から子へと一本につないだ鎖の先頭の節点</summary>
    /// <param name="head">先頭の節点</param>
    /// <param name="chain">後に続く節点</param>
    /// <returns>先頭の節点</returns>
    private static TreeNode Chain(TreeNode head, params BaseNode[] chain)
    {
        var parent = head;
        foreach (var node in chain)
        {
            parent.AddChild(node);
            parent = node as TreeNode ?? parent;
        }

        return head;
    }

    /// <summary>csc の実行 file を置いた一時 directory の project を build した記録</summary>
    private sealed class SiteLog : IDisposable
    {
        /// <summary>記録した project</summary>
        private readonly Project project;

        /// <summary>project の directory を作って指定の file を置く処理</summary>
        /// <param name="present">project の directory に置く file の名前</param>
        public SiteLog(string present = "csc.dll")
        {
            File.WriteAllText(PathOf(present), "");
            project = new Project { Name = "Target.csproj", ProjectFile = PathOf("Target.csproj") };
            Build.AddChild(project);
        }

        /// <summary>project の directory</summary>
        public string Root { get; } =
            System.IO.Directory.CreateTempSubdirectory("compiler-sites-facts").FullName;

        /// <summary>build の記録</summary>
        public Build Build { get; } = new();

        /// <summary>対象の csc の呼出し</summary>
        public CscInvocation Sut => new(PathOf("Target.csproj"), [], PathOf("obj/Target.dll"));

        /// <summary>project の directory の中の絶対 path</summary>
        public string PathOf(string relative) => Path.Combine(Root, relative);

        /// <summary>target の中で二つの source を引数と item の両方で受け取った csc の記録</summary>
        /// <param name="target">target の名前</param>
        /// <param name="output">csc の出力の project 相対 path</param>
        /// <param name="compiler">引数の前に記録する実行 file の名前</param>
        /// <param name="name">task の名前</param>
        public void Compile(
            string target,
            string output,
            string compiler = "csc",
            string name = "Csc"
        )
        {
            var task = new LoggedTask
            {
                Name = name,
                CommandLineArguments =
                    $"{PathOf(compiler)} /noconfig /out:{output} domain/Result.cs Other.cs",
            };
            Add(
                target,
                Chain(
                    task,
                    new Parameter { Name = "Sources" },
                    new Item { Text = "domain/Result.cs" }
                )
            );
        }

        /// <summary>節点一つを持つ target の追加</summary>
        public void Add(string target, BaseNode node)
        {
            var added = new Target { Name = target };
            added.AddChild(node);
            project.AddChild(added);
        }

        /// <inheritdoc />
        public void Dispose() => System.IO.Directory.Delete(Root, recursive: true);
    }
}
