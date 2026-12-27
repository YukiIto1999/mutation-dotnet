using System.Text.Json.Nodes;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>中断した走行の再開記録が、壊れた記録や別の走行の記録から判定を引き継がないことの検査</summary>
/// <remarks>占有中の拒否、未知の token、引数と入力の不一致、完了済みの拒否は tests/e2e/medium/interruption/verify-interruption.sh が観測する</remarks>
public sealed class RunCheckpointFacts
{
    /// <summary>中断した走行が確認した入力の指紋</summary>
    private const string Input = "sha-a";

    /// <summary>手で壊した記録は、未知の token と同じ理由で拒否され、壊していない記録だけが再開できること</summary>
    /// <param name="change">記録の壊し方</param>
    /// <param name="resumable">再開できるべきか</param>
    [Test]
    [Arguments("none", true)]
    [Arguments("truncated", false)]
    [Arguments("null", false)]
    [Arguments("no-finished", false)]
    [Arguments("version", false)]
    [Arguments("token", false)]
    [Arguments("no-inputs", false)]
    public async Task Only_an_intact_record_of_the_same_run_resumes(string change, bool resumable)
    {
        var output = Directory.CreateTempSubdirectory("mutation-checkpoint").FullName;
        try
        {
            var token = Interrupt(output);
            var state = Path.Combine(output, "work", "continuations", token, "state.json");
            await File.WriteAllTextAsync(state, Tamper(await File.ReadAllTextAsync(state), change));

            var opened = RunCheckpoint.Open(Request(output), 0, token);

            if (resumable)
            {
                await Assert.That(opened.IsFailed(out _, out var checkpoint)).IsFalse();
                using (checkpoint)
                {
                    await Assert.That(checkpoint!.IsResume).IsTrue();
                    await Assert.That(checkpoint.AcceptInputs([Input])).IsNull();
                }
            }
            else
            {
                await Assert
                    .That(Refusal(opened))
                    .IsEqualTo(
                        Refusal(
                            RunCheckpoint.Open(Request(output), 0, Guid.NewGuid().ToString("N"))
                        )
                    );
            }
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    /// <summary>GUID の書式でない token は、同じ directory に解決される記録があっても再開しないこと</summary>
    /// <param name="prefix">token の前に付ける path</param>
    /// <param name="suffix">token の後に付ける path</param>
    [Test]
    [Arguments("./", "")]
    [Arguments("", "/.")]
    public async Task A_token_that_is_not_a_bare_guid_never_resumes(string prefix, string suffix)
    {
        var output = Directory.CreateTempSubdirectory("mutation-checkpoint").FullName;
        try
        {
            var token = Interrupt(output);
            var disguised = string.Concat(prefix, token, suffix);
            var state = Path.Combine(output, "work", "continuations", token, "state.json");
            var record = JsonNode.Parse(await File.ReadAllTextAsync(state))!.AsObject();
            record["token"] = disguised;
            await File.WriteAllTextAsync(state, record.ToJsonString());

            var opened = RunCheckpoint.Open(Request(output), 0, disguised);

            await Assert
                .That(Refusal(opened))
                .IsEqualTo(
                    Refusal(RunCheckpoint.Open(Request(output), 0, Guid.NewGuid().ToString("N")))
                );
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    /// <summary>入力を確認したまま終わらなかった走行の記録の作成</summary>
    /// <param name="output">走行の出力先</param>
    /// <returns>再開に使う token</returns>
    private static string Interrupt(string output)
    {
        if (
            RunCheckpoint
                .Open(Request(output), 0, null)
                .IsFailed(out var failure, out var checkpoint)
        )
        {
            throw new InvalidOperationException(failure.Failure.ToString());
        }

        using (checkpoint)
        {
            if (checkpoint.AcceptInputs([Input]) is { } rejected)
            {
                throw new InvalidOperationException(rejected.ToString());
            }

            return checkpoint.Token;
        }
    }

    /// <summary>記録の一箇所の破壊</summary>
    /// <param name="json">書き出された記録</param>
    /// <param name="change">壊し方</param>
    /// <returns>壊した記録</returns>
    private static string Tamper(string json, string change)
    {
        var record = JsonNode.Parse(json)!.AsObject();
        switch (change)
        {
            case "truncated":
                return json[..(json.Length / 2)];
            case "null":
                return "null";
            case "no-finished":
                record.Remove("finished");
                break;
            case "version":
                record["version"] = 2;
                break;
            case "token":
                record["token"] = Guid.NewGuid().ToString("N");
                break;
            case "no-inputs":
                record["inputs"] = new JsonArray();
                break;
        }

        return record.ToJsonString();
    }

    /// <summary>開けなかった理由。開けたなら不在</summary>
    /// <param name="opened">開いた結果</param>
    /// <returns>開けなかった理由</returns>
    private static PipelineFailure? Refusal(Result<IRunCheckpoint, PipelineFailure> opened)
    {
        if (!opened.IsFailed(out var failure, out var checkpoint))
        {
            checkpoint.Dispose();
            return null;
        }

        return failure.Failure;
    }

    /// <summary>出力先だけを変えた同じ実効引数</summary>
    /// <param name="output">走行の出力先</param>
    /// <returns>再開の照合に使う引数</returns>
    private static RunRequest Request(string output) =>
        new(
            [new TargetProjects("/repo/Target.csproj", "/repo/Target.Tests.csproj", "Debug")],
            new MutationSelection([], null, false, [], []),
            new ExecutionSettings(1, false, false, false),
            output,
            false
        );
}
