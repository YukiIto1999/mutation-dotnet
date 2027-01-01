using Mutation.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>
    /// worker の代役が返す実行の結末
    /// 変異の assembly の中身だけで決まるものと対照が使う部品
    /// </summary>
    private static class RunOutcomes
    {
        /// <summary>変異の assembly の中身だけで決まる実行の結末(対照の結末に委ねるなら不在)</summary>
        public static NativeTestRun? ForMutant(
            string assembly,
            WorkerLaunchPlan launch,
            double budgetMs
        ) =>
            assembly switch
            {
                "kill" => Ran(
                    new NativeTestCompletion.TestsFailed(1),
                    NativeTestOutcome.Failed,
                    Stage.BatchMs
                ),
                "added" => Added(),
                "vanish" => Vanished(),
                "cancel" => Unfinished(new NativeTestCompletion.Cancelled(), Stage.BatchMs),
                "survive" => Ran(
                    new NativeTestCompletion.Passed(),
                    NativeTestOutcome.Passed,
                    Stage.BatchMs
                ),
                "slow" when budgetMs >= Runs.SlowMs => Ran(
                    new NativeTestCompletion.TestsFailed(1),
                    NativeTestOutcome.Failed,
                    Runs.SlowMs
                ),
                "tight" when launch.MemoryLimitBytes >= Runs.TightBytes => Ran(
                    new NativeTestCompletion.TestsFailed(1),
                    NativeTestOutcome.Failed,
                    Stage.BatchMs
                ),
                "bloat" or "tight" => Unfinished(
                    new NativeTestCompletion.MemoryExceeded(launch.MemoryLimitBytes ?? 0),
                    Stage.BatchMs
                ),
                "hang" or "slow" => TimedOut(budgetMs),
                _ => null,
            };

        /// <summary>元の名簿の唯一のテストが一件の結末で終わった実行</summary>
        public static NativeTestRun Ran(
            NativeTestCompletion completion,
            NativeTestOutcome outcome,
            double elapsed
        ) =>
            new(
                completion,
                [new NativeTestResult(TestId, "Calc.Add", outcome, outcome.ToString())],
                null,
                [],
                null,
                "",
                elapsed
            );

        /// <summary>テストの結果を一件も残さずに終わった実行</summary>
        public static NativeTestRun Unfinished(NativeTestCompletion completion, double elapsed) =>
            new(completion, [], null, [], null, "", elapsed);

        /// <summary>渡された予算を使い切って期限切れになった実行</summary>
        public static NativeTestRun TimedOut(double budgetMs) =>
            Unfinished(new NativeTestCompletion.TimedOut(budgetMs / 1000), budgetMs);

        /// <summary>元の名簿と違うテストだけが成功した実行</summary>
        public static NativeTestRun OtherRoster() =>
            Ran(new NativeTestCompletion.Passed(), NativeTestOutcome.Passed, Stage.BatchMs) with
            {
                Results =
                [
                    new NativeTestResult("other", "Calc.Other", NativeTestOutcome.Passed, "Passed"),
                ],
            };

        /// <summary>元のテストは成功して変異で増えたテストだけが失敗した実行</summary>
        private static NativeTestRun Added() =>
            new(
                new NativeTestCompletion.TestsFailed(1),
                [
                    new NativeTestResult(TestId, "Calc.Add", NativeTestOutcome.Passed, "Passed"),
                    new NativeTestResult(
                        Runs.AddedId,
                        Runs.AddedName,
                        NativeTestOutcome.Failed,
                        "Failed"
                    ),
                ],
                null,
                [],
                null,
                "",
                Stage.BatchMs
            );

        /// <summary>元のテストが消えて変異で増えたテストだけが成功した実行</summary>
        private static NativeTestRun Vanished() =>
            Ran(new NativeTestCompletion.Passed(), NativeTestOutcome.Passed, Stage.BatchMs) with
            {
                Results =
                [
                    new NativeTestResult(
                        Runs.AddedId,
                        Runs.AddedName,
                        NativeTestOutcome.Passed,
                        "Passed"
                    ),
                ],
            };
    }
}
