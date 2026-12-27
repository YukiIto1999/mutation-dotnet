using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>全テストが成功しなかった基準観測の理由の検査</summary>
public sealed class BaselineFailureFacts
{
    /// <summary>落ちたテストの名前と worker が伝えた失敗の記述が理由に残り、全件が成功すれば理由が無いこと</summary>
    [Test]
    public async Task The_reason_carries_the_failure_text_of_the_failing_test()
    {
        WorkerTestResult passed = new("t-a", "A", 10, WorkerContract.StatusPassed, [], 0, []);
        WorkerTestResult failed = new(
            "t-b",
            "B",
            20,
            WorkerContract.StatusFailed,
            [],
            0,
            [],
            "failed: Npgsql.PostgresException: 42703: column \"status\" does not exist\nat B.Run()"
        );

        await Assert
            .That(BaselineFailure.Describe([passed, failed], original: false))
            .IsEqualTo(
                "inactive baseline did not pass 1 of 2 tests: B\n"
                    + "t-b (B): failed: Npgsql.PostgresException: 42703: column \"status\" does not exist\nat B.Run()"
            );
        await Assert
            .That(BaselineFailure.Describe([passed, failed], original: true))
            .StartsWith("original baseline did not pass 1 of 2 tests: B\n");
        await Assert.That(BaselineFailure.Describe([passed], original: true)).IsNull();
    }

    /// <summary>落ちたテストが多ければ、名前は 50 件までを並べて残りの件数を添え、失敗の記述は先頭の 3 件だけにすること</summary>
    /// <param name="count">落ちたテストの数</param>
    /// <param name="rest">名前の列の後に続く文字列</param>
    [Test]
    [Arguments(50, "T49\n")]
    [Arguments(52, "T49 (and 2 more)\n")]
    public async Task A_long_list_of_failed_tests_is_cut_to_the_first_names(int count, string rest)
    {
        WorkerTestResult[] failed =
        [
            .. Enumerable
                .Range(0, count)
                .Select(at => new WorkerTestResult(
                    $"t{at}",
                    $"T{at}",
                    10,
                    WorkerContract.StatusFailed,
                    [],
                    0,
                    [],
                    at == 1 ? null : $"failure {at}"
                )),
        ];

        await Assert
            .That(BaselineFailure.Describe(failed, original: false))
            .IsEqualTo(
                $"inactive baseline did not pass {count} of {count} tests: {string.Join(", ", Enumerable.Range(0, 49).Select(at => $"T{at}"))}, {rest}"
                    + "t0 (T0): failure 0\nt1 (T1): the runner reported no failure text\nt2 (T2): failure 2"
            );
    }
}
