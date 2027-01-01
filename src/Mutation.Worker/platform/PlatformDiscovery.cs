using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform の server mode によるテスト一覧の取得</summary>
public static class PlatformDiscovery
{
    /// <summary>exit の通知の後に実行体が自分で終わるのを待つ上限(過ぎたら実行体を殺す処理)</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

    /// <summary>実行体を server mode の子 process で起動しての uid 付き一覧の取得</summary>
    /// <remarks>発見に対応しない実行体や発見の要求が失敗した実行体の場合は一覧を空と見せずに失敗させる処理</remarks>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="targetPath">実行する worker が読み込んだ対象 DLL の絶対 path</param>
    /// <param name="arguments">
    /// 発見にも適用する実行体の引数
    /// 結果を置くのは走行専用の出力先
    /// </param>
    /// <returns>発見したテストの uid と表示名を発見順に並べた列(group の node は除外)</returns>
    public static IReadOnlyList<DiscoveredTest> List(
        string testAssembly,
        string targetPath,
        params string[] arguments
    )
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var startInfo = Server(testAssembly, targetPath, port);
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
            using var process = new Process { StartInfo = startInfo };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var exited = false;
            try
            {
                using var channel = PlatformChannel.Accept(
                    listener,
                    () => process.HasExited ? $"exit code {process.ExitCode}" : null
                );
                var tests = Discover(channel);
                // SIGKILL で止めた実行体ではテストのコードが ProcessExit などに置いた後始末が走らないため exit の通知で実行体が自分で終わるようにする処理
                exited = process.WaitForExit(ExitGrace);
                return tests;
            }
            finally
            {
                if (!exited)
                {
                    Kill(process);
                }
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>実行体を子孫ごと殺す処理</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 既に終了している競合は無害
        }
    }

    /// <summary>
    /// 発見の子 process の起動の設定
    /// 起動するのはテストの配備先ではテスト実行体(そうでなければ worker の発見専用の入口)
    /// </summary>
    private static ProcessStartInfo Server(string testAssembly, string targetPath, int port)
    {
        var start = new ProcessStartInfo(
            Environment.ProcessPath
                ?? throw new InvalidOperationException("dotnet host の path が分からない")
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(testAssembly)!,
        };
        if (HostEnvironment.RunsInTestDeployment)
        {
            start.ArgumentList.Add(testAssembly);
            start.ArgumentList.Add("--server");
            start.ArgumentList.Add("--client-port");
        }
        else
        {
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.ChangeExtension(testAssembly, ".runtimeconfig.json"));
            start.ArgumentList.Add(typeof(PlatformDiscovery).Assembly.Location);
            start.ArgumentList.Add("--mtp-discovery");
            start.ArgumentList.Add(testAssembly);
            start.ArgumentList.Add(Path.GetDirectoryName(targetPath)!);
            start.ArgumentList.Add(Path.GetFileNameWithoutExtension(targetPath));
        }
        start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    /// <summary>実行側と同じ DLL を読み込む発見専用の子 process の入口</summary>
    /// <param name="assemblyPath">テスト assembly の絶対 path</param>
    /// <param name="directory">差し替える対象 assembly の directory</param>
    /// <param name="name">対象 assembly の単純名</param>
    /// <param name="port">親 worker の接続先</param>
    /// <param name="arguments">テストの実行と同じ出力先と基盤固有の引数</param>
    /// <returns>テスト実行体の終了コード</returns>
    internal static int Serve(
        string assemblyPath,
        string directory,
        string name,
        string port,
        string[] arguments
    )
    {
        HostEnvironment.Prepare(assemblyPath, directory, name);
        var entry = HostEnvironment.OpenPlatformEntry(assemblyPath);
        string[] command = ["--server", "--client-port", port, .. arguments];
        return entry.Invoke(null, [command]) as int? ?? 0;
    }

    /// <summary>接続済みの実行体への発見の要求と通知の取り込み</summary>
    private static List<DiscoveredTest> Discover(PlatformChannel channel)
    {
        var testing = channel.Initialize();
        if (!PlatformChannel.IsTrue(testing, "supportsDiscovery"))
        {
            throw new InvalidOperationException(
                "テスト実行体が server mode でのテストの発見に対応しない"
            );
        }

        var tests = new List<DiscoveredTest>();
        var id = channel.Request(
            "testing/discoverTests",
            new JsonObject { ["runId"] = Guid.NewGuid().ToString() }
        );
        var reply = channel.Await(id, notification => Collect(notification, tests));
        if (reply.Error is { } error)
        {
            throw new InvalidOperationException($"server mode でのテストの発見が失敗した: {error}");
        }

        channel.Notify("exit", null);
        return tests;
    }

    /// <summary>testUpdates 通知一件からのテスト node の取り込み(group の node は除外)</summary>
    private static void Collect(JsonElement notification, List<DiscoveredTest> tests)
    {
        foreach (var node in PlatformNodes.Of(notification))
        {
            if (node.TryGetProperty("node-type", out var type) && type.GetString() == "group")
            {
                continue;
            }

            tests.Add(DiscoveredTest.Read(node));
        }
    }
}
