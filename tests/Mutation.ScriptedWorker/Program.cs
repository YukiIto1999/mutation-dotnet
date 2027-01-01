using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Mutation.Protocol;
using Mutation.ScriptedWorker;

// 本物の worker と同じ引数・一行 JSON で往復し応答だけを台本から返す処理
var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
await socket.ConnectAsync(new UnixDomainSocketEndPoint(ArgumentAfter("--channel")));
using var stream = new NetworkStream(socket);
using var reader = new StreamReader(stream, new UTF8Encoding(false));
using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
var behavior = ScriptedBehavior.Load(ArgumentAfter("--results-directory"));

// 正常に終わった印を書く処理(検査が path を渡したときのみ)
// 本物の worker で動くテストのコードが ProcessExit に置く後始末の代わり
if (
    Environment.GetEnvironmentVariable("MUTATION_SCRIPTED_EXIT_MARKER") is
    { Length: > 0 } exitMarker
)
{
    AppDomain.CurrentDomain.ProcessExit += (_, _) => File.WriteAllText(exitMarker, "");
}

// 検査が path を渡したときだけ worker の出力を引き継いで worker より長く残る process を起動して識別子を書く処理
// テストのコードが起動したまま残す daemon の代わり
if (Environment.GetEnvironmentVariable("MUTATION_SCRIPTED_DAEMON") is { Length: > 0 } daemonId)
{
    using var daemon = Process.Start("/bin/sh", ["-c", "exec sleep 600"]);
    await File.WriteAllTextAsync(daemonId, $"{daemon.Id}");
}

// 検査が量を渡したときだけ応える前に stdout と stderr の両方へその文字数を書く処理(多く書くテストの代わり)
if (int.TryParse(Environment.GetEnvironmentVariable("MUTATION_SCRIPTED_NOISE"), out var noise))
{
    await Console.Out.WriteLineAsync(new string('o', noise));
    await Console.Error.WriteLineAsync(new string('e', noise));
}
while (await reader.ReadLineAsync() is { } line)
{
    var request = JsonSerializer.Deserialize<WorkerRequest>(line, serializer);
    var response = await behavior.AnswerAsync(request);
    foreach (var progress in behavior.TakeProgress())
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(progress, serializer));
    }

    await behavior.CrashAfterProgressAsync(LingerAsync);
    await writer.WriteLineAsync(JsonSerializer.Serialize(response, serializer));
    if (request is WorkerRequest.Shutdown)
    {
        break;
    }
}

return 0;

// 検査が待ちを渡したときだけ異常終了の前に接続を閉じてその間だけ残る動作
// OS が process の接続を閉じてから終了を知らせるまでの間の代わり
async Task LingerAsync()
{
    if (
        int.TryParse(
            Environment.GetEnvironmentVariable("MUTATION_SCRIPTED_LINGER_MS"),
            out var linger
        )
    )
    {
        socket.Shutdown(SocketShutdown.Both);
        await Task.Delay(linger);
    }
}

string ArgumentAfter(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length
        ? args[index + 1]
        : throw new InvalidOperationException($"{name} が指定されていない");
}
