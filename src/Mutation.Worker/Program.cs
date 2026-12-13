using System.IO.Pipes;
using System.Text;
using Mutation.Worker;

if (args is ["--mtp-discovery", var assembly, var directory, var name, var port, .. var arguments])
{
    return PlatformDiscovery.Serve(assembly, directory, name, port, arguments);
}

var requestHandle = ArgumentAfter("--request-handle");
var responseHandle = ArgumentAfter("--response-handle");
var resultsDirectory = ArgumentAfter("--results-directory");
using var requests = new AnonymousPipeClientStream(PipeDirection.In, requestHandle);
using var responses = new AnonymousPipeClientStream(PipeDirection.Out, responseHandle);
using var reader = new StreamReader(requests, new UTF8Encoding(false));
using var writer = new StreamWriter(responses, new UTF8Encoding(false)) { AutoFlush = true };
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
