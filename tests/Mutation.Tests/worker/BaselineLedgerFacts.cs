extern alias mutationWorker;
using mutationWorker::Mutation.Protocol;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>baseline の台帳と、元の assembly の対照に限った切替の不在の検査</summary>
public sealed class BaselineLedgerFacts
{
    /// <summary>要求した全テストに要求順で一件ずつ結果が付き、種別が成功・失敗・skip・未実行に分かれること</summary>
    [Test]
    public async Task Every_requested_test_gets_exactly_one_qualified_result()
    {
        var ledger = new BaselineLedger(
            Inert(),
            ["pass", "fail", "skip", "absent"],
            id => $"T.{id}",
            attributeCoverage: true
        );

        ledger.Start("fail");
        ledger.Settle("fail", 3, TestResultKind.Failed);
        ledger.Start("pass");
        ledger.Settle("pass", 2, TestResultKind.Passed);
        ledger.Settle("skip", 0, TestResultKind.Skipped);
        ledger.Finish();
        var response = ledger.Response();

        await Assert.That(response is WorkerResponse.Baselined).IsTrue();
        var tests = ((WorkerResponse.Baselined)response).Tests;
        await Assert
            .That(string.Join(',', tests.Select(t => $"{t.Id}:{t.Status}:{t.Passed}")))
            .IsEqualTo("pass:passed:True,fail:failed:False,skip:skipped:False,absent:notrun:False");
        await Assert.That(tests[3].Name).IsEqualTo("T.absent");
    }

    /// <summary>失敗を一件でも観測したテストは、後の成功があっても失敗のままであること</summary>
    [Test]
    public async Task Failure_is_not_erased_by_a_later_pass()
    {
        var ledger = new BaselineLedger(Inert(), ["row"], id => id, attributeCoverage: true);

        ledger.Settle("row", 1, TestResultKind.Failed);
        ledger.Settle("row", 1, TestResultKind.Passed);

        await Assert
            .That(((WorkerResponse.Baselined)ledger.Response()).Tests[0].Status)
            .IsEqualTo(WorkerContract.StatusFailed);
    }

    /// <summary>失敗したテストの結果に最初の失敗の記述が残り、成功したテストには残らないこと</summary>
    [Test]
    public async Task Failed_result_keeps_the_first_failure_text()
    {
        var ledger = new BaselineLedger(Inert(), ["row", "ok"], id => id, attributeCoverage: false);

        ledger.Settle(
            "row",
            1,
            TestResultKind.Failed,
            "failed: System.InvalidOperationException: first"
        );
        ledger.Settle(
            "row",
            1,
            TestResultKind.Failed,
            "failed: System.InvalidOperationException: second"
        );
        ledger.Settle("ok", 1, TestResultKind.Passed);
        ledger.Finish();

        var tests = ((WorkerResponse.Baselined)ledger.Response()).Tests;
        await Assert
            .That(tests[0].Failure)
            .IsEqualTo("failed: System.InvalidOperationException: first");
        await Assert.That(tests[1].Failure).IsNull();
    }

    /// <summary>結果が欠けた実行を後続の成功で置き換えないことの検査</summary>
    /// <returns>対照の結果の検査</returns>
    [Test]
    public async Task Incomplete_batch_result_is_not_erased_by_a_later_pass()
    {
        var ledger = new BaselineLedger(Inert(), ["row"], id => id, attributeCoverage: false);

        ledger.Settle("row", 0, null);
        ledger.Settle("row", 1, TestResultKind.Passed);
        ledger.Finish();

        var response = (WorkerResponse.Baselined)ledger.Response();
        await Assert.That(response.Tests[0].Status).IsEqualTo(WorkerContract.StatusNotRun);
        await Assert.That(response.Tests[0].Passed).IsFalse();
        await Assert.That(response.BatchMs).IsNotNull();
    }

    /// <summary>要求外のテストの結果やテスト結果の外の異常は baseline 全体の失敗になること</summary>
    [Test]
    public async Task Unrequested_result_or_fault_fails_the_baseline()
    {
        var unrequested = new BaselineLedger(Inert(), ["a"], id => id, attributeCoverage: true);
        unrequested.Settle("a", 1, TestResultKind.Passed);
        unrequested.Settle("x", 1, TestResultKind.Passed);
        var faulted = new BaselineLedger(Inert(), ["a"], id => id, attributeCoverage: true);
        faulted.Settle("a", 1, TestResultKind.Passed);
        faulted.Fault("ITestCollectionCleanupFailure: boom");

        await Assert.That(unrequested.Response() is WorkerResponse.Failed).IsTrue();
        await Assert.That(faulted.Response() is WorkerResponse.Failed).IsTrue();
    }

    /// <summary>切替クラスのない assembly は、元の assembly の対照を明示したときだけ受け入れ、変異を活性化できないこと</summary>
    [Test]
    public async Task Missing_switch_is_accepted_only_for_an_explicit_original_baseline()
    {
        var plain = typeof(object).Assembly;
        InvalidOperationException? ordinary = null;
        try
        {
            SwitchAccessor.Bind(plain, instruction: "");
        }
        catch (InvalidOperationException exception)
        {
            ordinary = exception;
        }

        await Assert.That(ordinary).IsNotNull();
        await Assert.That(SwitchAccessor.Bind(plain, instruction: null).TakeReached()).IsFalse();
    }

    /// <summary>元の assembly の対照に使う、何も観測しない切替への操作</summary>
    private static SwitchAccessor Inert() =>
        SwitchAccessor.Bind(typeof(object).Assembly, instruction: null);
}
