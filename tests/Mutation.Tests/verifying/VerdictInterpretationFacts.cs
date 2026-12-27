using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>テストの観測を得られなかったやり取りの解釈の検査</summary>
public sealed class VerdictInterpretationFacts
{
    /// <summary>テスト結果を返さず終了した process の未判定</summary>
    [Test]
    public async Task Worker_exit_without_an_assertion_is_not_a_kill()
    {
        var verdict = VerdictInterpretation.Unobserved(
            new WorkerExchange(null),
            workerExited: true
        );
        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>期限切れでも取り消しでもなく応答がなく process が生きていれば、検出に数えず runner の失敗の未判定になること</summary>
    [Test]
    public async Task Missing_response_with_live_worker_is_an_unjudged_runner_failure()
    {
        var verdict = VerdictInterpretation.Unobserved(
            new WorkerExchange(null),
            workerExited: false
        );
        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>期限切れで止めた worker が既に終了していても、crash の検出でなく TimedOut になること</summary>
    [Test]
    public async Task Expired_deadline_is_timed_out_even_when_the_killed_worker_has_exited()
    {
        var verdict = VerdictInterpretation.Unobserved(
            new WorkerExchange(null, new Overrun.Deadline()),
            workerExited: true
        );
        await Assert.That(verdict is MutantVerdict.TimedOut).IsTrue();
    }

    /// <summary>失敗応答は検出にも時間超過にも数えず、worker が示した理由を持つ runner の失敗の未判定になること</summary>
    [Test]
    public async Task Failed_response_is_an_unjudged_runner_failure_carrying_the_reason()
    {
        var exchange = new WorkerExchange(new WorkerResponse.Failed("adapter error"));
        var verdict = VerdictInterpretation.Unobserved(exchange, workerExited: false);
        await Assert
            .That(
                verdict
                    is MutantVerdict.Unjudged
                    {
                        Cause: UnjudgedCause.RunnerFailure { Detail: var detail }
                    }
                    && detail.Contains("adapter error", StringComparison.Ordinal)
            )
            .IsTrue();
    }

    /// <summary>失敗応答を返した後に worker が終了していても、変異による crash の検出でなく runner の失敗になること</summary>
    [Test]
    public async Task Failed_response_stays_a_runner_failure_when_the_worker_has_exited()
    {
        var exchange = new WorkerExchange(new WorkerResponse.Failed("adapter error"));
        await Assert
            .That(
                VerdictInterpretation.Unobserved(exchange, workerExited: true)
                    is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
            )
            .IsTrue();
    }

    /// <summary>run への応答として想定外の種類が返ったら、検出に数えず runner の失敗になること</summary>
    [Test]
    public async Task Unexpected_response_kind_is_an_unjudged_runner_failure()
    {
        var verdict = VerdictInterpretation.Unobserved(
            new WorkerExchange(new WorkerResponse.Opened()),
            workerExited: false
        );
        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>init の失敗の理由が、worker の失敗応答、想定外の応答、期限切れ、常駐メモリの超過、終了の別に残ること</summary>
    [Test]
    public async Task Init_failure_names_why_the_host_did_not_open()
    {
        var failed = VerdictInterpretation.InitFailure(
            new WorkerExchange(new WorkerResponse.Failed("no host"))
        );
        var unexpected = VerdictInterpretation.InitFailure(
            new WorkerExchange(new WorkerResponse.Done())
        );
        var expired = VerdictInterpretation.InitFailure(
            new WorkerExchange(null, new Overrun.Deadline())
        );
        var bloated = VerdictInterpretation.InitFailure(
            new WorkerExchange(null, new Overrun.Memory(2L << 30))
        );
        var exited = VerdictInterpretation.InitFailure(new WorkerExchange(null));

        await Assert.That(failed.Detail).IsEqualTo("the test host did not open: no host");
        await Assert.That(unexpected.Detail).Contains("Done");
        await Assert.That(expired.Detail).Contains("deadline");
        await Assert.That(bloated.Detail).Contains("2048 MiB");
        await Assert.That(exited.Detail).Contains("exited");
    }
}
