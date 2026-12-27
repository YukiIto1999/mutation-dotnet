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
    /// <summary>exit の通知の後、実行体が自分で終わるのを待つ上限。過ぎたら殺す</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

    /// <summary>実行体を server mode の子 process で起動しての uid 付き一覧の取得</summary>
    /// <remarks>発見に対応しない実行体や、発見の要求が失敗した実行体は、一覧を空と見せずに失敗させる</remarks>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="targetPath">実行する worker が読み込んだ対象 DLL の絶対 path</param>
    /// <param name="arguments">発見にも適用する実行体の引数。結果は走行専用の出力先に置く</param>
    /// <returns>発見したテストの uid と表示名の発見順の列。group の node は含まない</returns>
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
                // SIGKILL で止めた実行体では、テストのコードが ProcessExit などに置いた後始末が走らないため、exit の通知で自分で終わらせる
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

    /// <summary>実行体を子孫ごと殺す</summary>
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

    /// <summary>testUpdates 通知一件からのテスト node の取り込み。group の node は除く</summary>
    private static void Collect(JsonElement notification, List<DiscoveredTest> tests)
    {
        foreach (var node in PlatformNodes.Of(notification))
        {
            if (node.TryGetProperty("node-type", out var type) && type.GetString() == "group")
            {
                continue;
            }

            var uid = node.TryGetProperty("uid", out var uidElement)
                ? uidElement.GetString() ?? ""
                : "";
            var name = node.TryGetProperty("display-name", out var displayName)
                ? displayName.GetString() ?? ""
                : "";
            tests.Add(
                new DiscoveredTest(uid, name)
                {
                    Type = TypeOf(node),
                    Method = MethodOf(node),
                    Traits = TraitsOf(node),
                }
            );
        }
    }

    /// <summary>node の test class の完全名。実行体が位置を報告しなければ不在</summary>
    private static string? TypeOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("location.type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() is not { Length: > 0 } name
        )
        {
            return null;
        }

        return
            node.TryGetProperty("location.namespace", out var space)
            && space.ValueKind == JsonValueKind.String
            && space.GetString() is { Length: > 0 } prefix
            ? $"{prefix}.{name}"
            : name;
    }

    /// <summary>node の trait の key と value の組。実行体は `traits` を key 一つの object の配列で報告し、value のない trait の value は空文字列になる</summary>
    private static KeyValuePair<string, string>[] TraitsOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("traits", out var traits)
            || traits.ValueKind != JsonValueKind.Array
        )
        {
            return [];
        }

        return traits
            .EnumerateArray()
            .Where(trait => trait.ValueKind == JsonValueKind.Object)
            .SelectMany(trait => trait.EnumerateObject())
            .Select(pair =>
                KeyValuePair.Create(
                    pair.Name,
                    pair.Value.ValueKind == JsonValueKind.String
                        ? pair.Value.GetString() ?? ""
                        : pair.Value.GetRawText()
                )
            )
            .ToArray();
    }

    /// <summary>node の test method の名前。引数の型の並びは除く。実行体が位置を報告しなければ不在</summary>
    private static string? MethodOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("location.method", out var method)
            || method.ValueKind != JsonValueKind.String
            || method.GetString() is not { Length: > 0 } name
        )
        {
            return null;
        }

        var open = name.IndexOf('(', StringComparison.Ordinal);
        return open < 0 ? name : name[..open];
    }
}

/// <summary>発見したテスト一件の素性</summary>
/// <param name="Uid">実行体が受け付けるテストの一意識別子</param>
/// <param name="DisplayName">テストの表示名</param>
public sealed record DiscoveredTest(string Uid, string DisplayName)
{
    /// <summary>テストを宣言した class の完全名。実行体が位置を報告しなければ不在</summary>
    public string? Type { get; init; }

    /// <summary>テストの method の名前。実行体が位置を報告しなければ不在</summary>
    public string? Method { get; init; }

    /// <summary>実行体が報告したテストの trait の key と value の組</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Traits { get; init; } = [];
}
