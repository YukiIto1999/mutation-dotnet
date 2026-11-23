using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform の server mode によるテスト一覧の取得</summary>
public static class PlatformDiscovery
{
    /// <summary>実行体を server mode の子 process で起動しての uid 付き一覧の取得</summary>
    /// <remarks>発見に対応しない実行体や、発見の要求が失敗した実行体は、一覧を空と見せずに失敗させる</remarks>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>発見したテストの uid と表示名の発見順の列。group の node は含まない</returns>
    public static IReadOnlyList<DiscoveredTest> List(string testAssembly)
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("dotnet host の path が分からない");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var startInfo = new ProcessStartInfo
            {
                FileName = host,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(testAssembly) ?? ".",
            };
            startInfo.ArgumentList.Add(testAssembly);
            startInfo.ArgumentList.Add("--server");
            startInfo.ArgumentList.Add("--client-port");
            startInfo.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            startInfo.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
            using var process = new Process { StartInfo = startInfo };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                using var channel = PlatformChannel.Accept(
                    listener,
                    () => process.HasExited ? $"exit code {process.ExitCode}" : null
                );
                return Discover(channel);
            }
            finally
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
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>接続済みの実行体への発見の要求と通知の取り込み</summary>
    private static List<DiscoveredTest> Discover(PlatformChannel channel)
    {
        var testing = channel.Initialize();
        if (!PlatformChannel.IsTrue(testing, "supportsDiscovery"))
        {
            throw new InvalidOperationException("テスト実行体が server mode でのテストの発見に対応しない");
        }

        var tests = new List<DiscoveredTest>();
        var id = channel.Request("testing/discoverTests", new JsonObject { ["runId"] = Guid.NewGuid().ToString() });
        var reply = channel.Await(id, notification => Collect(notification, tests));
        if (reply.Error is { } error)
        {
            throw new InvalidOperationException($"server mode でのテストの発見が失敗した: {error}");
        }

        channel.Notify("exit", null);
        return tests;
    }

    /// <summary>testUpdates 通知一件からのテスト node の取り込み。group の node は除く</summary>
    private static void Collect(JsonElement notification, List<DiscoveredTest> tests)
    {
        foreach (var node in PlatformNodes.Of(notification))
        {
            if (node.TryGetProperty("node-type", out var type) && type.GetString() == "group")
            {
                continue;
            }

            var uid = node.TryGetProperty("uid", out var uidElement) ? uidElement.GetString() ?? "" : "";
            var name = node.TryGetProperty("display-name", out var displayName) ? displayName.GetString() ?? "" : "";
            tests.Add(new DiscoveredTest(uid, name));
        }
    }
}

/// <summary>発見したテスト一件の素性</summary>
/// <param name="Uid">実行体が受け付けるテストの一意識別子</param>
/// <param name="DisplayName">テストの表示名</param>
public sealed record DiscoveredTest(string Uid, string DisplayName);
