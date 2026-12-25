using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>親 process から一行ずつ届く指示の解釈と、開いたテストホストへの委譲</summary>
/// <param name="responses">応答を書く pipe</param>
/// <param name="sentinels">応答ごとの区切りを書く本来の標準出力</param>
/// <param name="resultsDirectory">テスト実行体が成果物を書く directory</param>
internal sealed class WorkerSession(TextWriter responses, TextWriter sentinels, string resultsDirectory) : IDisposable
{
    private readonly JsonSerializerOptions serializer = new(JsonSerializerDefaults.Web);
    private ITestHost? host;
    private bool original;
    private int sequence;

    /// <summary>指示が尽きるか終了の指示を受けるまでの応答</summary>
    /// <param name="requests">指示を読む pipe</param>
    public async Task ServeAsync(TextReader requests)
    {
        while (await requests.ReadLineAsync() is { } line)
        {
            sequence++;
            if (!Handle(line))
            {
                break;
            }
        }
    }

    /// <summary>開いたテストホストの解放</summary>
    public void Dispose() => host?.Dispose();

    /// <summary>一行の指示への応答。戻り値は次の指示を読むか</summary>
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

    /// <summary>終了以外の指示の実行と応答。実行の例外は失敗の応答として返す</summary>
    private void Dispatch(WorkerRequest request)
    {
        try
        {
            Respond(
                request switch
                {
                    WorkerRequest.Init init => Open(init),
                    WorkerRequest.Discover => new WorkerResponse.Discovered(Host().Discover()) { Excluded = Host().Excluded },
                    WorkerRequest.Baseline baseline => Host().Baseline(baseline),
                    WorkerRequest.Run run => RunMutant(run),
                    WorkerRequest.SerialControl or WorkerRequest.Step when original =>
                        new WorkerResponse.Failed("元の assembly の対照として開いたホストでは、単位ごとの実行と状態の照合ができない"),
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

    private void Respond(WorkerResponse response)
    {
        responses.WriteLine(JsonSerializer.Serialize(response, serializer));
        sentinels.WriteLine($"{WorkerContract.OutputSentinel} {sequence}");
    }

    private ITestHost Host() => host ?? throw new InvalidOperationException("init が先に要る");

    private WorkerResponse.Opened Open(WorkerRequest.Init init)
    {
        host = HostSelection.Open(init.TestAssembly, init.MutatedDirectory, init.TargetAssemblyName, resultsDirectory, init.Original,
            init.ExcludedTraits, init.TestingPlatformApplication);
        original = init.Original;
        return new WorkerResponse.Opened(HostEnvironment.Loaded(init.TargetAssemblyName), HostEnvironment.OfFile(init.TestAssembly))
        {
            SupportsUnfilteredRoster = host is PlatformTestHost { SupportsUnfilteredRoster: true },
        };
    }

    // 元の assembly の対照には活性化する切替がないため、変異の run を生存に見せずに断る
    private WorkerResponse RunMutant(WorkerRequest.Run run)
    {
        if (original)
        {
            return new WorkerResponse.Failed("元の assembly の対照として開いたホストでは変異を実行できない");
        }
        var target = Host();
        if (run.RequireFullRoster
            && target is PlatformTestHost { SupportsUnfilteredRoster: true } platform)
        {
            return platform.RunAll(run, batch => responses.WriteLine(JsonSerializer.Serialize<WorkerResponse>(batch, serializer)));
        }
        return HostEnvironment.IsPreactivated && MutatedRoster(target.Discover(), run) is { } mutated
            ? RunMutatedRoster(target, run, mutated)
            : target.Run(run);
    }

    /// <summary>事前活性化した変異の下で発見した名簿が、要求の前提にした無変異の名簿から変わったときの変異後の名簿</summary>
    /// <remarks>data source の列挙を通る変異は、テストの識別子を変えるか、テストを増減させる。要求したテストが無いか、全件の要求で件数が違えば変わったとみなす</remarks>
    /// <param name="discovered">変異の下で発見した全テストの識別子</param>
    /// <param name="run">無変異の名簿の識別子で求めた実行</param>
    /// <returns>名簿が変わっていれば変異後の名簿。変わっていなければ不在</returns>
    private static IReadOnlyList<string>? MutatedRoster(IReadOnlyList<string> discovered, WorkerRequest.Run run)
    {
        var known = discovered.ToHashSet(StringComparer.Ordinal);
        var changed = run.TestIds.Any(id => !known.Contains(id)) || (run.RequireFullRoster && discovered.Count != run.TestIds.Count);
        return changed ? discovered : null;
    }

    /// <summary>変わった名簿の全テストの実行。応答に変異後の名簿を添え、判定を変異後の名簿の観測で裏付けさせる</summary>
    /// <remarks>名簿の変化そのものは検出に数えない。変異後の名簿のテストが失敗したときだけ検出になる</remarks>
    private static WorkerResponse RunMutatedRoster(ITestHost target, WorkerRequest.Run run, IReadOnlyList<string> mutated) =>
        target.Run(run with { TestIds = mutated, RequireFullRoster = false }) switch
        {
            WorkerResponse.RunCompleted completed => completed with { MutatedRoster = mutated },
            WorkerResponse.Failed failed => failed with { Error = $"変異の下で名簿が変わり、変異後の名簿 {mutated.Count} 件の実行を確かめられない: {failed.Error}" },
            var other => other,
        };
}
