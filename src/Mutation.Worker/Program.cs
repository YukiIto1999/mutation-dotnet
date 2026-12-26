using System.Net.Sockets;
using System.Text;
using Mutation.Worker;

if (args is ["--mtp-discovery", var assembly, var directory, var name, var port, .. var arguments])
{
    return PlatformDiscovery.Serve(assembly, directory, name, port, arguments);
}

var channel = ArgumentAfter("--channel");
var resultsDirectory = ArgumentAfter("--results-directory");
using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
try
{
    await socket.ConnectAsync(new UnixDomainSocketEndPoint(channel));
}
catch (SocketException error)
{
    // 起動を終える前に CLI が終わったか、この worker を待つのをやめた
    await Console.Error.WriteLineAsync($"CLI に接続できない: {error.Message}");
    return 1;
}

using var stream = new NetworkStream(socket);
using var reader = new StreamReader(stream, new UTF8Encoding(false));
using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
var realOut = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(Console.Error);
using var session = new WorkerSession(writer, realOut, resultsDirectory);
await session.ServeAsync(reader);
return 0;

string ArgumentAfter(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length
        ? args[index + 1]
        : throw new InvalidOperationException($"{name} が指定されていない");
}
