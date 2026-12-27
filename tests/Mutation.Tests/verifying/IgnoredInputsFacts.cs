using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>無視対象の省略の根拠にする生成先を binlog の評価から読む境界の検査</summary>
/// <remarks>StructuredLogger の BinaryLogger は記録の間だけ process の環境変数を書き換えるため他の検査と並行させない</remarks>
[NotInParallel]
public sealed partial class IgnoredInputsFacts
{
    /// <summary>隔離した build の作業領域の基点</summary>
    private static readonly string Workspace = Path.Combine(
        Path.GetTempPath(),
        "ignored-inputs-facts",
        "workspace"
    );

    /// <summary>作業領域の中で生成先を評価した project</summary>
    private static readonly string Target = Path.Combine(Workspace, "Target", "Target.csproj");

    /// <summary>作業領域の project の各評価が記録した領域内の生成先の集合</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Outputs_come_from_every_workspace_evaluation_inside_the_workspace()
    {
        var external = Path.Combine(
            Path.GetDirectoryName(Workspace)!,
            "outside",
            "External",
            "External.csproj"
        );
        var escaping = Path.Combine(Workspace, "Escaping", "Escaping.csproj");
        var outputs = Read(
            [
                .. Evaluated(
                    1,
                    Target,
                    ("BaseOutputPath", @"bin\"),
                    ("BaseIntermediateOutputPath", @"obj\"),
                    ("OutputPath", @"bin\Release\net8.0\"),
                    ("intermediateoutputpath", "obj/Release/net8.0/"),
                    (
                        "MSBuildProjectExtensionsPath",
                        Path.Combine(Workspace, "Target", "obj") + Path.DirectorySeparatorChar
                    ),
                    ("TargetPath", "bin/Release/net8.0/Target.dll")
                ),
                .. Evaluated(
                    2,
                    Target,
                    ("OutputPath", @"bin\Release\net10.0\"),
                    ("IntermediateOutputPath", @"obj\Release\net10.0\")
                ),
                .. Evaluated(3, external, ("OutputPath", "../../workspace/Target/leak/")),
                .. Evaluated(
                    4,
                    escaping,
                    ("OutputPath", "../../escaped/"),
                    ("BaseOutputPath", "  "),
                    ("ArtifactsPath", "./")
                ),
                Started(5, Path.Combine(Workspace, "Unfinished", "Unfinished.csproj")),
                Finished(
                    6,
                    Path.Combine(Workspace, "Unstarted", "Unstarted.csproj"),
                    ("OutputPath", "bin/")
                ),
            ],
            binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
        );

        string[] expected =
        [
            Path.Combine(Workspace, "Target", "bin"),
            Path.Combine(Workspace, "Target", "obj"),
            Path.Combine(Workspace, "Target", "bin", "Release", "net8.0"),
            Path.Combine(Workspace, "Target", "obj", "Release", "net8.0"),
            Path.Combine(Workspace, "Target", "bin", "Release", "net10.0"),
            Path.Combine(Workspace, "Target", "obj", "Release", "net10.0"),
        ];
        await Assert.That(outputs.ToArray()).IsEquivalentTo(expected);
    }

    /// <summary>終端の記録の前で切れた binlog の拒否</summary>
    /// <param name="dropped">展開した記録の末尾から除く byte 数</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(1)]
    [Arguments(16)]
    public async Task A_binlog_cut_before_its_end_record_is_refused(int dropped)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                Evaluated(1, Target, ("OutputPath", "bin/")),
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Truncated(binlog, dropped))
            )
        );

        await Assert.That(error.Message).IsNotEmpty();
    }

    /// <summary>評価の終わりの記録の中身を読めない binlog は、終端まで揃っていても、その評価を飛ばさずに拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_binlog_with_an_unreadable_evaluation_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "fixture/")),
                    .. Evaluated(2, Target, ("OutputPath", "bin/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Damaged(binlog))
            )
        );

        await Assert.That(error.Message).IsNotEmpty();
    }

    /// <summary>一つの評価に同じ生成先の property が二つある binlog は、後に正しい評価が続いても拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_duplicated_output_property_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/"), ("OUTPUTPATH", "fixture/")),
                    .. Evaluated(2, Target, ("OutputPath", "bin/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
            )
        );

        await Assert.That(error.Message).Contains("OUTPUTPATH");
    }

    /// <summary>同じ評価の終了が二度ある binlog の拒否</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_repeated_evaluation_end_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/")),
                    Finished(1, Target, ("OutputPath", "fixture/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
            )
        );

        await Assert.That(error.Message).Contains("評価 1 の終了");
    }

    /// <summary>終端の前で切れた binlog は、読めた範囲に重複があっても、読み切れないことを理由に拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_cut_binlog_is_refused_as_unreadable_before_any_ambiguity()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/")),
                    Finished(1, Target, ("OutputPath", "fixture/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Truncated(binlog, 1))
            )
        );

        await Assert.That(error.Message).DoesNotContain("評価 1 の終了");
    }
}
