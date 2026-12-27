using System.Security.Cryptography;
using System.Text.Json;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>完了した走行を拒み試行ごとの判定記録を保持する file の再開記録</summary>
/// <param name="token">出力先の中で走行を識別する鍵</param>
/// <param name="directory">走行専用の作業 directory</param>
/// <param name="gate">同じ走行の試行を一つに制限する占有 handle</param>
/// <param name="invocation">再開の指定を除いた実効引数の指紋</param>
/// <param name="previous">再開元の記録。初回は不在</param>
internal sealed class RunCheckpoint(
    string token,
    string directory,
    FileStream gate,
    string invocation,
    RunCheckpointRecord? previous
) : IRunCheckpoint
{
    /// <summary>入力照合と完了の状態を表す記録の版</summary>
    private const int Version = 1;

    /// <summary>同じ走行の各試行が照合する記録の file 名</summary>
    private const string StateFile = "state.json";

    /// <summary>完了を示す値が欠けた記録を拒否する書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>未知の識別子と壊れた記録に対する共通の失敗</summary>
    private static readonly PipelineFailure.ContinuationUnavailable NoCheckpoint = new(
        "対応する再開記録がないか、記録が壊れています"
    );

    /// <summary>入力を確認した走行の状態。入力を確認するまでは完了の確定に使用不可</summary>
    private RunCheckpointRecord? state = previous;

    /// <inheritdoc />
    public string Token => token;

    /// <inheritdoc />
    public bool IsResume { get; } = previous is not null;

    /// <inheritdoc />
    public string WorkDirectory => directory;

    /// <inheritdoc />
    public string AttemptDirectory { get; } =
        Path.Combine(directory, $"attempt-{Guid.NewGuid():N}");

    /// <summary>走行を占有して再開元の識別子と引数を検証する入口</summary>
    /// <param name="request">対象順を含む実効引数。再開記録自体は照合から除外</param>
    /// <param name="scoreThresholdBits">報告の終了判定に使う閾値のビット列</param>
    /// <param name="resume">再開元の識別子。不在なら新しい走行</param>
    /// <returns>占有した再開記録または開けなかった理由</returns>
    public static Result<IRunCheckpoint, PipelineFailure> Open(
        RunRequest request,
        long scoreThresholdBits,
        string? resume
    )
    {
        if (resume is not null && !Guid.TryParseExact(resume, "N", out _))
        {
            return Result.Failed<PipelineFailure>(NoCheckpoint);
        }

        var token = resume ?? Guid.NewGuid().ToString("N");
        var directory = Path.Combine(request.OutputDirectory, "work", "continuations", token);
        var statePath = Path.Combine(directory, StateFile);
        var invocation = InvocationOf(request, scoreThresholdBits);
        FileStream? gate = null;
        try
        {
            if (resume is null)
            {
                Directory.CreateDirectory(directory);
            }
            else if (!File.Exists(statePath))
            {
                return Result.Failed<PipelineFailure>(NoCheckpoint);
            }

            gate = new FileStream(
                Path.Combine(directory, "run.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            RunCheckpointRecord? previous = null;
            if (resume is not null)
            {
                using var stored = File.OpenRead(statePath);
                previous = JsonSerializer.Deserialize<RunCheckpointRecord>(stored, Serializer);
                if (Reject(previous, token, invocation) is { } rejected)
                {
                    return Result.Failed<PipelineFailure>(rejected);
                }
            }

            var checkpoint = new RunCheckpoint(token, directory, gate, invocation, previous);
            gate = null;
            return Result.Succeeded<IRunCheckpoint>(checkpoint);
        }
        catch (JsonException)
        {
            return Result.Failed<PipelineFailure>(NoCheckpoint);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.ContinuationUnavailable(
                    $"再開記録を占有できません: {error.Message}"
                )
            );
        }
        finally
        {
            gate?.Dispose();
        }
    }

    /// <inheritdoc />
    public PipelineFailure? AcceptInputs(IReadOnlyList<string> inputs)
    {
        if (state is null)
        {
            return Save(
                new RunCheckpointRecord(Version, token, invocation, inputs, Finished: false)
            );
        }

        return state.Inputs.SequenceEqual(inputs, StringComparer.Ordinal)
            ? null
            : new PipelineFailure.ContinuationUnavailable(
                "検証可能な入力の指紋が前の試行と一致しません"
            );
    }

    /// <inheritdoc />
    public PipelineFailure? Finish() =>
        state is { } record ? Save(record with { Finished = true }) : null;

    /// <inheritdoc />
    public void Dispose() => gate.Dispose();

    /// <summary>占有中の記録を置き換える原子的な確定</summary>
    /// <param name="record">入力照合と完了の新しい状態</param>
    /// <returns>書き出しに失敗した理由。確定したなら不在</returns>
    private PipelineFailure.ContinuationUnavailable? Save(RunCheckpointRecord record)
    {
        var path = Path.Combine(directory, StateFile);
        var pending = path + ".tmp";
        try
        {
            using (var stream = File.Create(pending))
            {
                JsonSerializer.Serialize(stream, record, Serializer);
                stream.Flush(flushToDisk: true);
            }

            File.Move(pending, path, overwrite: true);
            state = record;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new PipelineFailure.ContinuationUnavailable(
                $"再開記録を確定できません: {error.Message}"
            );
        }
    }

    /// <summary>build の前に再開できない理由の判定</summary>
    /// <param name="record">占有した走行の永続記録</param>
    /// <param name="token">今回の呼び出しが指定した識別子</param>
    /// <param name="invocation">今回の実効引数の指紋</param>
    /// <returns>記録の拒否理由。入力の照合へ進めるなら不在</returns>
    private static PipelineFailure.ContinuationUnavailable? Reject(
        RunCheckpointRecord? record,
        string token,
        string invocation
    )
    {
        if (record is not { Version: Version, Inputs.Count: > 0 } || record.Token != token)
        {
            return NoCheckpoint;
        }

        if (record.Finished)
        {
            return new PipelineFailure.ContinuationUnavailable("この走行は中断せずに終了済みです");
        }

        return record.Invocation == invocation
            ? null
            : new PipelineFailure.ContinuationUnavailable(
                "実行の指定が前の試行と一致しません。同じ引数を指定してください"
            );
    }

    /// <summary>実効引数の内容を平文で残さない走行の識別</summary>
    /// <param name="request">引数から解釈された全対象と実行の指定</param>
    /// <param name="scoreThresholdBits">報告の終了判定に使う閾値のビット列</param>
    /// <returns>再開の指定を除いた実効引数の SHA-256</returns>
    private static string InvocationOf(RunRequest request, long scoreThresholdBits) =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        request.Targets,
                        request.Selection,
                        request.Execution,
                        request.OutputDirectory,
                        request.WithBaseline,
                        request.RecordEvidence,
                        ScoreThresholdBits = scoreThresholdBits,
                    }
                )
            )
        );
}

/// <summary>同じ走行の再開を許す条件の永続記録</summary>
/// <param name="Version">記録の書式と照合の方針の版</param>
/// <param name="Token">現在の出力先にある走行の識別子</param>
/// <param name="Invocation">再開の指定を除いた実効引数の指紋</param>
/// <param name="Inputs">対象の指定の順に並ぶ検証可能な入力指紋</param>
/// <param name="Finished">中断せず終わり再開を受け付けないか</param>
internal sealed record RunCheckpointRecord(
    int Version,
    string Token,
    string Invocation,
    IReadOnlyList<string> Inputs,
    bool Finished
);
