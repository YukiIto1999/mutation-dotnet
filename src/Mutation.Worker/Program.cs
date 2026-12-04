using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Mutation.Worker;
using Mutation.Protocol;

[assembly: SuppressMessage(
    "Critical Code Smell",
    "S3776:Cognitive Complexity of methods should not be too high",
    Scope = "member",
    Target = "~M:Program.<Main>$(System.String[])",
    Justification = "S3776 の導入前からある複雑度 16 の既存違反。基線台帳 S3776-001 に記録し、15 以下へ分割した時点で抑止を外す"
)]

if (args is ["--mtp-discovery", var assembly, var directory, var name, var port, .. var arguments])
{
    return PlatformDiscovery.Serve(assembly, directory, name, port, arguments);
}

var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var requestHandle = ArgumentAfter("--request-handle");
var responseHandle = ArgumentAfter("--response-handle");
var resultsDirectory = ArgumentAfter("--results-directory");
using var requests = new AnonymousPipeClientStream(PipeDirection.In, requestHandle);
using var responses = new AnonymousPipeClientStream(PipeDirection.Out, responseHandle);
using var reader = new StreamReader(requests, new UTF8Encoding(false));
using var writer = new StreamWriter(responses, new UTF8Encoding(false)) { AutoFlush = true };
var realOut = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(Console.Error);
ITestHost? host = null;
var original = false;
var sequence = 0;

void Respond(WorkerResponse response)
{
    writer.WriteLine(JsonSerializer.Serialize(response, serializer));
    realOut.WriteLine($"{WorkerContract.OutputSentinel} {sequence}");
}

while (await reader.ReadLineAsync() is { } line)
{
    sequence++;
    if (line.Length == 0)
    {
        continue;
    }

    WorkerRequest? request;
    try
    {
        request = JsonSerializer.Deserialize<WorkerRequest>(line, serializer);
    }
    catch (JsonException exception)
    {
        Respond(new WorkerResponse.Failed($"指示を解釈できない: {exception.Message}"));
        continue;
    }

    if (request is null)
    {
        Respond(new WorkerResponse.Failed("指示が空"));
        continue;
    }

    if (request is WorkerRequest.Shutdown)
    {
        Respond(new WorkerResponse.Done());
        break;
    }

    try
    {
        Respond(
            request switch
            {
                WorkerRequest.Init init => Open(init),
                WorkerRequest.Discover => new WorkerResponse.Discovered(Host().Discover()),
                WorkerRequest.Baseline baseline => Host().Baseline(baseline),
                WorkerRequest.Run run => RunMutant(run),
                WorkerRequest.Step step => Host().Step(step),
                _ => new WorkerResponse.Failed("未知の指示"),
            }
        );
    }
    catch (Exception exception) when (exception is not OutOfMemoryException)
    {
        Respond(new WorkerResponse.Failed(exception.ToString()));
    }
}

host?.Dispose();
return 0;

ITestHost Host() => host ?? throw new InvalidOperationException("init が先に要る");

WorkerResponse Open(WorkerRequest.Init init)
{
    host = HostSelection.Open(init.TestAssembly, init.MutatedDirectory, init.TargetAssemblyName, resultsDirectory, init.Original,
        init.TestingPlatformApplication);
    original = init.Original;
    return new WorkerResponse.Opened(HostEnvironment.Loaded(init.TargetAssemblyName), HostEnvironment.OfFile(init.TestAssembly))
    {
        SupportsUnfilteredRoster = host is PlatformTestHost { SupportsUnfilteredRoster: true },
        SupportsStep = host is XunitTestHost && !init.Original,
    };
}

// 元の assembly の対照には活性化する切替がないため、変異の run を生存に見せずに断る
WorkerResponse RunMutant(WorkerRequest.Run run)
{
    if (original)
    {
        return new WorkerResponse.Failed("元の assembly の対照として開いたホストでは変異を実行できない");
    }
    var target = Host();
    if (run.RequireFullRoster
        && target is PlatformTestHost { SupportsUnfilteredRoster: true } platform)
    {
        return platform.RunAll(run, batch => writer.WriteLine(JsonSerializer.Serialize<WorkerResponse>(batch, serializer)));
    }
    if (run.RequireFullRoster && target.Discover().Count != run.TestIds.Count)
    {
        return new WorkerResponse.Failed("mutant test roster differs from the unmutated baseline");
    }
    return target.Run(run);
}

string ArgumentAfter(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length
        ? args[index + 1]
        : throw new InvalidOperationException($"{name} が指定されていない");
}
