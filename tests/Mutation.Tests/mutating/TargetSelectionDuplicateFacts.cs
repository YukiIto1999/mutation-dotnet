using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class TargetSelectionFacts
{
    /// <summary>同じ target framework のテストの compile が、出力、引数、評価のどれか一つだけでも違って二通り記録されていれば、どちらかに決めず失敗にすること</summary>
    /// <param name="difference">二通り目の compile で変えるもの</param>
    [Test]
    [Arguments("output")]
    [Arguments("arguments")]
    [Arguments("runner")]
    [Arguments("target path")]
    [Arguments("reference path")]
    public async Task Two_distinct_compiles_of_one_framework_are_unresolved(string difference)
    {
        var sut = SutCompilation("net10.0");
        var first = TestCompilation("net10.0", sut);
        var other = Path.Combine(Root, "other", "Calc.Tests.dll");
        var second = difference switch
        {
            "output" => first with { Invocation = first.Invocation with { OutputPath = other } },
            "arguments" => first with
            {
                Invocation = first.Invocation with
                {
                    Arguments = [.. first.Invocation.Arguments, "/define:OTHER"],
                },
            },
            "runner" => first with { TestRunner = NativeRunner.Vstest },
            "target path" => first with { TargetPath = other },
            _ => first with { TargetRefPath = other },
        };

        var selected = TargetSelection.Select(
            [sut, first, second],
            Frameworks(["net10.0"], ["net10.0"]),
            Projects(null)
        );

        await Assert
            .That(
                selected.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.CompilationUnresolved
                        {
                            ProjectPath: var path,
                            Reason: var reason
                        }
                    && path == Tests
                    && reason.Contains("2 通り", StringComparison.Ordinal)
            )
            .IsTrue();
    }

    /// <summary>引数と出力が同じ compile の重複は一つに数えること</summary>
    [Test]
    public async Task Identical_duplicate_records_count_as_one_compile()
    {
        var sut = SutCompilation("net10.0");
        var test = TestCompilation("net10.0", sut);
        var duplicate = test with
        {
            Invocation = test.Invocation with { Arguments = [.. test.Invocation.Arguments] },
        };

        var selected = TargetSelection.Select(
            [sut, test, duplicate],
            Frameworks(["net10.0"], ["net10.0"]),
            Projects(null)
        );

        await Assert.That(selected.IsFailed(out _, out _)).IsFalse();
    }
}
