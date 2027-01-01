using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>台本に基づく worker の応答と受信指示の記録</summary>
/// <remarks>
/// results directory の script.json に置くキー別の応答
/// run のキーは shared:{変異の連番} と isolated:{変異の連番}
/// 後ろに :{識別子,…} を付けたキーはその列だけを要求した run で優先
/// 実行形の区別は run 指示の probe 上限の有無
/// discover のキーは discover で baseline のキーは baseline:{識別子}
/// 被覆の帰属を求めない baseline で先に引くのは batch-baseline
/// baseline の結果は要求順の観測と重複を除いた Ambient
/// Baselined 以外の baseline 応答は観測の連結を打ち切る失敗
/// 台本にない指示や識別子は失敗の応答
/// journal.log の列は pid・指示・実行形・変異の連番・テスト識別子・打ち切り方で区切りは縦棒
/// 打ち切り方は全失敗の記録を求めた run が all で後に全体の実行が控える部分の run が partial で最初の失敗で打ち切るほかの run が first
/// 検出かつ未到達の応答を返した共有 worker は後続の run も失敗させる汚染状態
/// delays.json は同じキーの応答の前に待つ ms(負なら応答なし)
/// 待ちの台本を読むのは run と discover と init と batch-baseline だけ
/// 応答を待たせる検査のための台本
/// serial-control のキーは名簿の順で行う直列の対照の応答
/// 所要時間の順を求めた要求で引くのはその所要時間を , で繋いで後ろに : を挟んで添えたキー
/// init のキーは init:shared と init:isolated
/// 環境変数で活性化済みの process が読むのは isolated
/// 台本にない init は開設の応答
/// crashes.json は run のキーごとのテスト識別子の列
/// 要求したテストが列の識別子を全て含めば応答せずに process を終了(空の列なら常に終了)
/// テストが test host ごと落とす異常終了を再現する台本
/// exit の指示も journal.log に書き込み
/// step のキーは step:{変異の連番}:{識別子} で不活性の step の連番は -1
/// 台本にない不活性の step は状態を変えない成功
/// 台本にない変異の step は失敗
/// 後ろに |after:{変異の連番} を付けたキーは同じ process がその変異の step を先に受けたときに優先
/// |without:{識別子} を付けたキーは同じ process がその単位をまだ走らせていないときに優先
/// </remarks>
internal sealed partial class ScriptedBehavior
{
    /// <summary>台本の file 名</summary>
    private const string ScriptFileName = "script.json";

    /// <summary>応答の前に待つ時間の台本の file 名</summary>
    private const string DelayFileName = "delays.json";

    /// <summary>応答せずに process を終える run の台本の file 名</summary>
    private const string CrashFileName = "crashes.json";

    /// <summary>
    /// init の応答のキーの接頭辞
    /// 環境変数で活性化済みかどうかに応じて接頭辞に続くのは shared か isolated
    /// </summary>
    private const string InitKeyPrefix = "init";

    /// <summary>受けた指示の記録の file 名</summary>
    private const string JournalFileName = "journal.log";

    /// <summary>discover の応答を置く台本のキー</summary>
    private const string DiscoverKey = "discover";

    /// <summary>テスト識別子別の baseline 応答のキー接頭辞</summary>
    private const string BaselineKeyPrefix = "baseline";

    /// <summary>被覆の帰属を求めない一括の baseline に答える台本のキー</summary>
    private const string BatchBaselineKey = "batch-baseline";

    /// <summary>run 以外の指示で実行形と変異の連番に書く値</summary>
    private const string NoValue = "-";

    /// <summary>一行 JSON の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>実行形と変異の連番から run 応答への対応</summary>
    private readonly Dictionary<string, WorkerResponse> script;

    /// <summary>台本のキーから応答の前に待つ ms への対応(負なら応答なし)</summary>
    private readonly Dictionary<string, int> delaysMs;

    /// <summary>run のキーから要求に全て含まれれば process を終えるテスト識別子の列への対応</summary>
    private readonly Dictionary<string, string[]> crashes;

    /// <summary>受けた指示の記録の path</summary>
    private readonly string journalPath;

    /// <summary>独立した実行の台本と記録先の束ね</summary>
    /// <param name="script">指示のキー別の応答</param>
    /// <param name="delaysMs">指示のキー別の応答前の待ち</param>
    /// <param name="crashes">run のキー別のテスト識別子の列(要求に全て含まれれば process を終了)</param>
    /// <param name="journalPath">この実行だけが使う記録の path</param>
    private ScriptedBehavior(
        Dictionary<string, WorkerResponse> script,
        Dictionary<string, int> delaysMs,
        Dictionary<string, string[]> crashes,
        string journalPath
    )
    {
        this.script = script;
        this.delaysMs = delaysMs;
        this.crashes = crashes;
        this.journalPath = journalPath;
    }

    /// <summary>results directory にある台本の読み込み</summary>
    /// <param name="resultsDirectory">台本と記録を置く directory</param>
    /// <returns>台本どおりに応える挙動</returns>
    public static ScriptedBehavior Load(string resultsDirectory)
    {
        var json = File.ReadAllText(Path.Combine(resultsDirectory, ScriptFileName));
        var script =
            JsonSerializer.Deserialize<Dictionary<string, WorkerResponse>>(json, Serializer)
            ?? throw new InvalidOperationException("台本が空");
        var delayPath = Path.Combine(resultsDirectory, DelayFileName);
        var delays = File.Exists(delayPath)
            ? JsonSerializer.Deserialize<Dictionary<string, int>>(
                File.ReadAllText(delayPath),
                Serializer
            ) ?? []
            : [];
        return new ScriptedBehavior(
            script,
            delays,
            Lines(Path.Combine(resultsDirectory, CrashFileName)),
            Path.Combine(resultsDirectory, JournalFileName)
        )
        {
            matrix = Matrix(resultsDirectory),
        };
    }

    /// <summary>キーごとの文字列の列を持つ台本の読み込み</summary>
    /// <param name="path">台本の path</param>
    /// <returns>台本の対応(file が無ければ空)</returns>
    private static Dictionary<string, string[]> Lines(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, string[]>>(
                File.ReadAllText(path),
                Serializer
            ) ?? []
            : [];

    /// <summary>一指示の記録と応答</summary>
    /// <param name="request">受信した指示(解釈できない場合は不在)</param>
    /// <returns>台本に沿った応答</returns>
    public async Task<WorkerResponse> AnswerAsync(WorkerRequest? request) =>
        request switch
        {
            WorkerRequest.Init init => await OpenAsync(init),
            WorkerRequest.Discover => await DiscoverAsync(),
            WorkerRequest.Baseline baseline => await BaselineAsync(baseline),
            WorkerRequest.Run run => await RunAsync(run),
            WorkerRequest.Step step => await StepAsync(step),
            WorkerRequest.SerialControl serial => await SerialControlAsync(serial),
            WorkerRequest.Shutdown => await ExitAsync(),
            _ => new WorkerResponse.Failed("台本にない指示"),
        };

    /// <summary>
    /// init の記録と開設の応答
    /// 起動時に活性化した process は isolated のキーで台本を読み込み
    /// </summary>
    /// <param name="init">開く対象の指定</param>
    /// <returns>台本が決める応答(台本になければ開設済みを示す応答)</returns>
    private async Task<WorkerResponse> OpenAsync(WorkerRequest.Init init)
    {
        await JournalAsync("init", NoValue, NoValue, [], NoValue);
        var activated = InjectionContract.Activated(init.Instruction) is not null;
        var key = $"{InitKeyPrefix}:{(activated ? "isolated" : "shared")}";
        await DelayAsync(key);
        var answer = script.GetValueOrDefault(key) ?? new WorkerResponse.Opened();
        supportsUnfilteredRoster =
            answer is WorkerResponse.Opened { SupportsUnfilteredRoster: true };
        return answer;
    }

    /// <summary>exit の記録と受理の応答</summary>
    /// <returns>終了の受理を示す応答</returns>
    private async Task<WorkerResponse> ExitAsync()
    {
        await JournalAsync("exit", NoValue, NoValue, [], NoValue);
        return new WorkerResponse.Done();
    }

    /// <summary>台本に基づくテスト発見の応答</summary>
    /// <returns>発見済みテストの応答か台本不足の失敗</returns>
    private async Task<WorkerResponse> DiscoverAsync()
    {
        await JournalAsync("discover", NoValue, NoValue, [], NoValue);
        await DelayAsync(DiscoverKey);
        return script.TryGetValue(DiscoverKey, out var scripted)
            ? scripted
            : new WorkerResponse.Failed("台本にない discover");
    }

    /// <summary>要求されたテストの基準観測の連結</summary>
    /// <param name="baseline">観測を求めるテストの識別子の列</param>
    /// <returns>要求順の基準観測か最初に遭遇した収集失敗</returns>
    private async Task<WorkerResponse> BaselineAsync(WorkerRequest.Baseline baseline)
    {
        await JournalAsync("baseline", NoValue, NoValue, baseline.TestIds, NoValue);
        if (!baseline.AttributeCoverage && script.TryGetValue(BatchBaselineKey, out var batch))
        {
            await DelayAsync(BatchBaselineKey);
            return batch;
        }

        var observations = new List<WorkerResponse.Baselined>();
        foreach (var testId in baseline.TestIds)
        {
            var key = $"{BaselineKeyPrefix}:{testId}";
            var answer = script.TryGetValue(key, out var scripted)
                ? scripted
                : new WorkerResponse.Failed($"台本にない baseline: {key}");
            if (baseline.TestIds.Count == 1 || answer is not WorkerResponse.Baselined observed)
            {
                return answer;
            }

            observations.Add(observed);
        }

        return new WorkerResponse.Baselined(
            observations.SelectMany(observed => observed.Tests).ToArray(),
            observations.SelectMany(observed => observed.Ambient).Distinct().ToArray()
        )
        {
            SessionMs = observations.TrueForAll(observed => observed.SessionMs.HasValue)
                ? observations.Sum(observed => observed.SessionMs)
                : null,
        };
    }

    /// <summary>台本が指す待ち(負なら殺されるまで応答なし)</summary>
    /// <param name="key">指示のキー</param>
    /// <returns>待ちを終えたことを表す task</returns>
    private async Task DelayAsync(string key)
    {
        if (delaysMs.TryGetValue(key, out var milliseconds))
        {
            await Task.Delay(milliseconds < 0 ? Timeout.Infinite : milliseconds);
        }
    }

    /// <summary>実行ごとの排他で保護した受信指示の追記</summary>
    /// <param name="request">受信した指示の種別</param>
    /// <param name="mode">共有か隔離の実行形の識別子</param>
    /// <param name="mutant">変異の連番か連番を持たない指示の目印</param>
    /// <param name="testIds">指示が持つテスト識別子の列</param>
    /// <param name="stop">run の打ち切り方か run 以外の指示の目印</param>
    /// <returns>追記完了を表す task</returns>
    /// <exception cref="IOException">journal への追記の失敗</exception>
    /// <exception cref="AbandonedMutexException">前の記録を書いていた worker の異常終了</exception>
    private Task JournalAsync(
        string request,
        string mode,
        string mutant,
        IEnumerable<string> testIds,
        string stop
    )
    {
        var line =
            $"{Environment.ProcessId}|{request}|{mode}|{mutant}|{string.Join(',', testIds)}|{stop}";
        var runName = Path.GetFileName(Path.GetDirectoryName(journalPath));
        using var mutex = new Mutex(initiallyOwned: false, $"Mutation.ScriptedWorker.{runName}");
        mutex.WaitOne();
        try
        {
            File.AppendAllText(journalPath, line + Environment.NewLine);
        }
        finally
        {
            mutex.ReleaseMutex();
        }

        return Task.CompletedTask;
    }
}
