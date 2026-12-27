using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Task = System.Threading.Tasks.Task;

namespace Mutation.Tests;

/// <summary>csc の後で中間の assembly を書き換えうる task を、swap を禁じる疑いとして見つける条件の検査</summary>
public sealed class AssemblyRewritesFacts
{
    /// <summary>対象の project の file</summary>
    private const string ProjectFile = "/work/Target/Target.csproj";

    /// <summary>csc が書く中間の assembly の絶対 path</summary>
    private const string Output = "/work/Target/obj/Target.dll";

    /// <summary>csc の開始時刻</summary>
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>記録された対象の csc の呼出し</summary>
    private static readonly CscInvocation Invocation = new(ProjectFile, [], Output);

    /// <summary>csc の終了以後に始まり、読むか写すだけと知られていない task が中間の assembly を受け取るときだけ疑うこと</summary>
    /// <param name="task">csc の後の task の名前</param>
    /// <param name="startedAfter">csc の開始からその task の開始までの秒数。csc は 10 秒で終わる</param>
    /// <param name="node">task が assembly の path を持つ節点の種類</param>
    /// <param name="suspected">疑うか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("Weave", 10, "absolute", true)]
    [Arguments("Weave", 20, "relative", true)]
    [Arguments("Weave", 20, "message", true)]
    [Arguments("Weave", 20, "items", true)]
    [Arguments("Weave", 20, "items and a message", true)]
    [Arguments("Weave", 5, "absolute", false)]
    [Arguments("Weave", 20, "other", false)]
    [Arguments("Copy", 20, "absolute", false)]
    [Arguments("copy", 20, "absolute", false)]
    public async Task Only_a_later_unknown_task_receiving_the_assembly_is_suspected(
        string task,
        int startedAfter,
        string node,
        bool suspected
    )
    {
        var build = Recorded(ProjectFile, Compile(0), Later(task, startedAfter, node));

        var suspect = new AssemblyRewrites(build).Suspect(Invocation);

        await Assert.That(suspect is not null).IsEqualTo(suspected);
        if (suspected)
        {
            await Assert.That(suspect!).Contains(task);
        }
    }

    /// <summary>同じ出力の csc が二度あれば最後の csc の後だけを調べ、他の project の task は見ないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_tasks_after_the_last_compile_of_the_same_project_are_examined()
    {
        var recompiled = Recorded(
            ProjectFile,
            Compile(0),
            Later("Weave", 15, "absolute"),
            Compile(20)
        );
        var elsewhere = new Build();
        elsewhere.AddChild(Project(ProjectFile, Compile(0)));
        elsewhere.AddChild(Project("/work/Other/Other.csproj", Later("Weave", 20, "absolute")));

        await Assert.That(new AssemblyRewrites(recompiled).Suspect(Invocation)).IsNull();
        await Assert.That(new AssemblyRewrites(elsewhere).Suspect(Invocation)).IsNull();
    }

    /// <summary>対象の csc が記録に無ければ、書き換えが無いとは判定しないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_missing_compile_is_not_taken_as_no_rewrite()
    {
        var build = Recorded(ProjectFile, Compile(0));

        await Assert
            .That(
                new AssemblyRewrites(build).Suspect(
                    Invocation with
                    {
                        OutputPath = "/work/Target/obj/Other.dll",
                    }
                )
            )
            .IsNotNull();
        await Assert
            .That(
                new AssemblyRewrites(build).Suspect(
                    Invocation with
                    {
                        ProjectFile = "/work/Other/Other.csproj",
                    }
                )
            )
            .IsNotNull();
    }

    /// <summary>一つの project の target を持つ build の記録</summary>
    private static Build Recorded(string projectFile, params Target[] targets)
    {
        var build = new Build();
        build.AddChild(Project(projectFile, targets));
        return build;
    }

    /// <summary>target を持つ project の記録</summary>
    private static Project Project(string projectFile, params Target[] targets)
    {
        var project = new Project
        {
            Name = Path.GetFileName(projectFile),
            ProjectFile = projectFile,
        };
        foreach (var target in targets)
        {
            project.AddChild(target);
        }

        return project;
    }

    /// <summary>指定の秒に始まり 10 秒で終わる、中間の assembly を書く csc の target</summary>
    private static Target Compile(int startedAfter) =>
        Timed(
            "CoreCompile",
            new LoggedTask
            {
                Name = "Csc",
                CommandLineArguments = "/noconfig /out:obj/Target.dll A.cs",
            },
            startedAfter
        );

    /// <summary>指定の秒に始まり、指定の形で path を持つ task の target</summary>
    private static Target Later(string name, int startedAfter, string node)
    {
        var task = new LoggedTask { Name = name };
        var items = new Parameter { Name = "Assemblies" };
        items.AddChild(new Item { Text = Output });
        if (node == "items and a message")
        {
            task.AddChild(new Message { Text = "Weaving obj/Target.dll" });
        }

        task.AddChild(
            node switch
            {
                "items" or "items and a message" => items,
                "absolute" => new Property { Name = "AssemblyFile", Value = Output },
                "relative" => new Property { Name = "AssemblyFile", Value = "obj/Target.dll" },
                "message" => new Message { Text = "Weaving obj/Target.dll" },
                _ => new Property { Name = "AssemblyFile", Value = "/work/Target/obj/Other.dll" },
            }
        );
        return Timed($"{name}Target", task, startedAfter);
    }

    /// <summary>task 一つを持ち、task が指定の秒に始まり 10 秒で終わる target</summary>
    private static Target Timed(string name, LoggedTask task, int startedAfter)
    {
        task.StartTime = Start.AddSeconds(startedAfter);
        task.EndTime = task.StartTime.AddSeconds(10);
        var target = new Target { Name = name };
        target.AddChild(task);
        return target;
    }
}
