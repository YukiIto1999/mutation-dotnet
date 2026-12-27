using System.Collections;
using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Processes;
using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process へ渡す環境変数の調整と、判定の再利用の同一性との整合の検査</summary>
public sealed class ChildEnvironmentFacts
{
    /// <summary>起動ごとに変わる識別子は子へ渡らず、値が変わっても同一性を変えないこと</summary>
    /// <remarks>同一性から除くのに子へ渡せば、テストの読む入力が変わっても前回の判定を継承してしまう</remarks>
    /// <param name="name">systemd、SSH、端末、shell が起動ごとに決める変数の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("INVOCATION_ID")]
    [Arguments("SSH_CONNECTION")]
    [Arguments("TMUX_PANE")]
    [Arguments("SHLVL")]
    public async Task A_launch_identifier_reaches_neither_the_child_nor_the_identity(string name)
    {
        var start = new ProcessStartInfo("/bin/true") { Environment = { [name] = "first" } };

        ChildEnvironment.Prepare(start);

        await Assert.That(start.Environment.ContainsKey(name)).IsFalse();
        await Assert.That(IdentityWith(name, "second")).IsEqualTo(IdentityWith(name, "first"));
    }

    /// <summary>働きを持つ変数は子へそのまま渡り、値の違いで同一性が変わること</summary>
    /// <param name="name">利用者か親の環境が決める変数の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("SSH_AUTH_SOCK")]
    [Arguments("DOTNET_EnableDiagnostics_IPC")]
    public async Task Any_other_variable_reaches_the_child_and_the_identity(string name)
    {
        var start = new ProcessStartInfo("/bin/true") { Environment = { [name] = "first" } };

        ChildEnvironment.Prepare(start);

        await Assert.That(start.Environment[name]).IsEqualTo("first");
        await Assert.That(IdentityWith(name, "second")).IsNotEqualTo(IdentityWith(name, "first"));
    }

    /// <summary>親の環境が決めていなければ、.NET の子に診断の socket と debugger の pipe を作らせないこと</summary>
    /// <param name="name">.NET の runtime が読む変数の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("DOTNET_EnableDiagnostics_IPC")]
    [Arguments("DOTNET_EnableDiagnostics_Debugger")]
    public async Task Diagnostics_are_off_unless_the_parent_environment_decides(string name)
    {
        var start = new ProcessStartInfo("/bin/true");
        start.Environment.Remove(name);

        ChildEnvironment.Prepare(start);

        await Assert.That(start.Environment[name]).IsEqualTo("0");
    }

    /// <summary>build の子と worker の起動情報が、起動ごとに変わる識別子を受け継がず、その子だけの変数を足すこと</summary>
    /// <remarks>この process の環境に置く識別子は、同時に走る他の検査の子にも渡らない</remarks>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Every_launch_starts_from_the_adjusted_environment()
    {
        var outer = Environment.GetEnvironmentVariable("WT_SESSION");
        Environment.SetEnvironmentVariable("WT_SESSION", "this launch");
        try
        {
            var build = ChildLaunch.StartInfo(
                ["/bin/true"],
                "/",
                new("ADDED_TO_BUILD", "build"),
                exitFile: null
            );
            var worker = WorkerClient.StartInfo(
                new WorkerLaunchPlan(
                    new WorkerHost("/host/dotnet", "/app/worker.dll")
                    {
                        PipeEnvironment = new("PIPE", "address"),
                    },
                    "/tests/Suite.dll",
                    "/work/target",
                    "Calc",
                    "/work/results",
                    null
                ),
                null,
                "/run/w",
                new Dictionary<string, string> { ["ADDED_TO_WORKER"] = "worker" },
                _ => false
            );

            await Assert.That(build.Environment.ContainsKey("WT_SESSION")).IsFalse();
            await Assert.That(build.Environment["ADDED_TO_BUILD"]).IsEqualTo("build");
            await Assert.That(worker.Environment.ContainsKey("WT_SESSION")).IsFalse();
            await Assert.That(worker.Environment["PIPE"]).IsEqualTo("address");
            await Assert.That(worker.Environment["ADDED_TO_WORKER"]).IsEqualTo("worker");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WT_SESSION", outer);
        }
    }

    /// <summary>一つの変数だけを足した環境の同一性</summary>
    private static string IdentityWith(string name, string value) =>
        ExecutionEnvironment.Identity(
            new Hashtable { ["HOME"] = "/home/u", [name] = value },
            "/work"
        );
}
