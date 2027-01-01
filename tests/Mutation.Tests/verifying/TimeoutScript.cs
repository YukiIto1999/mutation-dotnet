using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>
/// 二件のテストの名簿で予算がそのまま期限になる台本の実行と変異一件の計画と応答
/// 期限切れの判定の検査が共有する台本の実行と計画と応答
/// </summary>
internal static class TimeoutScript
{
    /// <summary>名簿の先頭のテスト名</summary>
    internal const string AddTest = "Calc.Add";

    /// <summary>変異一件の実行時間予算(台本の応えない実行が殺される期限)</summary>
    internal const double BudgetMs = 300;

    /// <summary>変異のない対照の run を指す連番</summary>
    internal const int ControlId = -1;

    /// <summary>二件のテストの名簿</summary>
    internal static readonly TestRoster Roster = new([AddTest, "Calc.Sub"], [10, 10]);

    /// <summary>猶予を持たず予算がそのまま期限になる設定</summary>
    internal static readonly RunDeadlines BudgetOnly = new(TimeSpan.Zero);

    /// <summary>応えない指示と猶予を決めた台本の実行</summary>
    internal static ScriptedWorkerRun Scripted(
        Dictionary<string, int> delays,
        RunDeadlines deadlines,
        params (string Key, WorkerResponse Answer)[] script
    ) => ScriptedWorkerRun.WithScriptedTiming(delays, deadlines, script);

    /// <summary>期限を超えた共有の実行と変異のない対照の終わらない実行を持つ台本の実行</summary>
    internal static ScriptedWorkerRun Contended() =>
        Scripted(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.SharedKey(1)] = ScriptedWorkerRun.NeverAnswers,
                [ScriptedWorkerRun.IsolatedKey(ControlId)] = ScriptedWorkerRun.NeverAnswers,
            },
            BudgetOnly,
            ScriptedWorkerRun.IsolatedAnswer(1, Killed())
        );

    /// <summary>共有 worker で実行する計画の組み立て</summary>
    internal static MutantPlan Resident(int mutantId, params int[] tests) =>
        new(new MutantId(mutantId), new MutantExecution.Resident(Order(tests), BudgetMs));

    /// <summary>名簿の連番からのテスト列の組み立て</summary>
    internal static TestIndex[] Order(params int[] tests) =>
        tests.Select(test => new TestIndex(test)).ToArray();

    /// <summary>先頭のテストが失敗した到達済みの run 応答</summary>
    internal static WorkerResponse.RunCompleted Killed() =>
        new(WorkerContract.OutcomeKilled, AddTest, 1, 1, true);

    /// <summary>全テストが成功した到達済みの run 応答</summary>
    internal static WorkerResponse.RunCompleted Survived() =>
        new(WorkerContract.OutcomeSurvived, null, 1, 1, true);
}
