using System.Collections;
using Microsoft.Build.Framework;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class BinlogCompilationsFacts
{
    /// <summary>一つの project context か評価の id が二つの project に対応する記録を使わず、同じ対応の再記録は受け入れること</summary>
    /// <param name="recorded">足す記録。repeat は同じ project の開始、context は同じ context での別 project の開始、evaluation は同じ id での別 project の評価</param>
    /// <param name="unreadable">記録を使えないとするか</param>
    [Test]
    [Arguments("repeat", false)]
    [Arguments("context", true)]
    [Arguments("evaluation", true)]
    public async Task One_context_or_evaluation_for_two_projects_makes_the_record_unusable(string recorded, bool unreadable)
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll");
        var other = recorded == "repeat" ? log.Sut : log.Tests;
        log.Dispatch(recorded == "evaluation" ? Evaluated(other, "TargetFramework", "net10.0") : Started(other));
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out var failed, out var build) && failed.Failure is PipelineFailure.BuildRecordUnreadable).IsEqualTo(unreadable);
        if (!unreadable)
        {
            await Assert.That(build!.Compilations.Select(c => c.Invocation.ProjectFile).ToArray()).IsEquivalentTo([log.Sut]);
        }
    }

    /// <summary>TargetFramework の無い評価は、外側の評価の TargetFrameworks の全てか、旧形式の TargetFrameworkVersion を framework とすること</summary>
    /// <param name="property">評価が持つ property の名前</param>
    /// <param name="value">property の値</param>
    /// <param name="declared">project が示す framework。カンマ区切り</param>
    /// <param name="compiled">compile に添える framework</param>
    [Test]
    [Arguments("TargetFrameworks", "net8.0; net10.0", "net8.0,net10.0", "")]
    [Arguments("TargetFrameworkVersion", "v4.7.2", "v4.7.2", "v4.7.2")]
    [Arguments("Configuration", "Release", "", "")]
    public async Task Frameworks_fall_back_to_the_outer_list_and_the_legacy_version(string property, string value, string declared, string compiled)
    {
        using var log = new RecordedLog();
        log.Dispatch(Evaluated(log.Sut, property, value));
        log.Dispatch(Started(log.Sut));
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out _, out var build)).IsFalse();
        await Assert.That(build!.Frameworks[log.Sut].ToArray()).IsEquivalentTo(declared.Split(',', StringSplitOptions.RemoveEmptyEntries));
        await Assert.That(build.Compilations.Single().TargetFramework).IsEqualTo(compiled);
    }

    /// <summary>対象の node の評価の id で、property 一つを持つ project の評価の終わり</summary>
    /// <param name="project">評価した project の path</param>
    /// <param name="property">property の名前</param>
    /// <param name="value">property の値</param>
    /// <returns>評価の終わりの event</returns>
    private static ProjectEvaluationFinishedEventArgs Evaluated(string project, string property, string value) =>
        new("finish")
        {
            ProjectFile = project,
            BuildEventContext = RecordedLog.Context(SutNode, BuildEventContext.InvalidTargetId, BuildEventContext.InvalidTaskId),
            Properties = new Dictionary<string, string> { [property] = value },
            Items = Array.Empty<DictionaryEntry>(),
        };

    /// <summary>対象の node の project context での project の build の開始</summary>
    /// <param name="project">build する project の path</param>
    /// <returns>build の開始の event</returns>
    private static ProjectStartedEventArgs Started(string project) =>
        new("start", "", project, "Build", Array.Empty<object>(), Array.Empty<object>())
        {
            BuildEventContext = RecordedLog.Context(SutNode, BuildEventContext.InvalidTargetId, BuildEventContext.InvalidTaskId),
        };
}
