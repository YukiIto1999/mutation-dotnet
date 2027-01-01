using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>親 process から一行ずつ届く指示の解釈と開いたテストホストへの委譲</summary>
/// <param name="responses">応答を書く口</param>
/// <param name="resultsDirectory">テスト実行体が成果物を書く directory</param>
internal sealed class WorkerSession(TextWriter responses, string resultsDirectory) : IDisposable
{
    private readonly JsonSerializerOptions serializer = new(JsonSerializerDefaults.Web);
    private ITestHost? host;
    private bool original;
    private bool preactivated;

    /// <summary>指示が尽きるか終了の指示を受けるまでの応答</summary>
    /// <param name="requests">指示を読む口</param>
    public async Task ServeAsync(TextReader requests)
    {
        while (await requests.ReadLineAsync() is { } line)
        {
            if (!Handle(line))
            {
                break;
            }
        }
    }

    /// <summary>開いたテストホストの解放</summary>
    public void Dispose() => host?.Dispose();

    /// <summary>一行の指示への応答(戻り値は次の指示を読むかどうか)</summary>
    private bool Handle(string line)
    {
        if (line.Length == 0)
        {
            return true;
        }

        WorkerRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<WorkerRequest>(line, serializer);
        }
        catch (JsonException exception)
        {
            Respond(new WorkerResponse.Failed($"指示を解釈できない: {exception.Message}"));
            return true;
        }

        switch (request)
        {
            case null:
                Respond(new WorkerResponse.Failed("指示が空"));
                return true;
            case WorkerRequest.Shutdown:
                Respond(new WorkerResponse.Done());
                return false;
            default:
                Dispatch(request);
                return true;
        }
    }

    /// <summary>
    /// 終了以外の指示の実行と応答
    /// 実行の例外を失敗の応答として返す処理
    /// </summary>
    private void Dispatch(WorkerRequest request)
    {
        try
        {
            Respond(
                request switch
                {
                    WorkerRequest.Init init => Open(init),
                    WorkerRequest.Discover => new WorkerResponse.Discovered(Host().Discover())
                    {
                        Excluded = Host().Excluded,
                    },
                    WorkerRequest.Baseline baseline => Host().Baseline(baseline),
                    WorkerRequest.Run run => RunMutant(run),
                    WorkerRequest.SerialControl or WorkerRequest.Step when original =>
                        new WorkerResponse.Failed(
                            "元の assembly の対照として開いたホストでは、単位ごとの実行と状態の照合ができない"
                        ),
                    WorkerRequest.SerialControl control => Host().SerialControl(control),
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

    private void Respond(WorkerResponse response) =>
        responses.WriteLine(JsonSerializer.Serialize(response, serializer));

    private ITestHost Host() => host ?? throw new InvalidOperationException("init が先に要る");

    private WorkerResponse.Opened Open(WorkerRequest.Init init)
    {
        host = HostSelection.Open(
            init.TestAssembly,
            init.MutatedDirectory,
            init.TargetAssemblyName,
            resultsDirectory,
            init.Instruction,
            init.ExcludedTraits,
            init.TestingPlatformApplication
        );
        original = init.Instruction is null;
        preactivated = InjectionContract.Activated(init.Instruction) is not null;
        return new WorkerResponse.Opened(
            HostEnvironment.Loaded(init.TargetAssemblyName),
            HostEnvironment.OfFile(init.TestAssembly)
        )
        {
            SupportsUnfilteredRoster = host is PlatformTestHost { SupportsUnfilteredRoster: true },
        };
    }

    // 元の assembly の対照には活性化する切替がないため変異の run を生存に見せずに断る処理
    private WorkerResponse RunMutant(WorkerRequest.Run run)
    {
        if (original)
        {
            return new WorkerResponse.Failed(
                "元の assembly の対照として開いたホストでは変異を実行できない"
            );
        }
        var target = Host();
        if (
            run.RequireFullRoster
            && target is PlatformTestHost { SupportsUnfilteredRoster: true } platform
        )
        {
            return platform.RunAll(run, Respond);
        }
        return preactivated ? PreactivatedRuns.Run(target, run) : target.Run(run);
    }
}
