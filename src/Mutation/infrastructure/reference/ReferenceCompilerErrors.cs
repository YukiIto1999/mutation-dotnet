using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

/// <summary>build の非零終了を project の compile 方針による source の拒否に帰属できるかの判定</summary>
/// <remarks>
/// binlog の error が持つのは記録した task と code と位置だけ
/// 方針による拒否と外部の障害は code の接頭辞では区別不能
/// 参照の欠落 (CS0006) や generator の失敗 (CS8785) は CS で始まる例
/// `TreatWarningsAsErrors` や analyzer の重大度で error にした診断は S1172 のように CS で始まらない診断
/// Roslyn は source に位置を持たない診断を位置なしで出力
/// MSBuild はその位置を task 名の `CSC` として記録
/// analyzer の例外 (AD0001) も同じ形
/// task が位置を付けない error (MSB6006 など) には MSBuild が task 要素の project file と行を補足
/// そこで code は見ない方針
/// 各 error に求める条件は csc に渡した source の行を指すこととその csc の引数が同じ作業領域の配置で成功した無変異の対照と一致すること
/// </remarks>
internal static class ReferenceCompilerErrors
{
    /// <summary>失敗した build の error を source の拒否に帰属できない理由</summary>
    /// <param name="binlog">失敗した build の binlog の path</param>
    /// <param name="control">同じ配置で成功した無変異の build の binlog の path(不在なら compiler の引数の照合なし)</param>
    /// <returns>全ての error を帰属できれば不在(できなければ最初に確かめられなかった理由)</returns>
    public static string? Unattributable(string binlog, string? control)
    {
        if (Read(binlog) is not { } failed)
        {
            return "失敗した build の binlog を読めない";
        }

        var reason = Rejecting(failed, out var invocations);
        if (reason is not null || control is null)
        {
            return reason;
        }

        return Read(control) is { } succeeded
            ? Changed(invocations, succeeded)
            : "無変異の対照の binlog を読めない";
    }

    /// <summary>読み取った build の error を source の拒否に帰属できない理由</summary>
    /// <param name="failed">失敗した build</param>
    /// <param name="control">同じ配置で成功した無変異の build(不在なら compiler の引数の照合なし)</param>
    /// <returns>全ての error を帰属できれば不在(できなければ最初に確かめられなかった理由)</returns>
    internal static string? Unattributable(Build failed, Build? control) =>
        Rejecting(failed, out var invocations)
        ?? (control is null ? null : Changed(invocations, control));

    /// <summary>全ての error が csc に渡した source の行を指すことの確認</summary>
    /// <param name="failed">失敗した build</param>
    /// <param name="invocations">error を記録した csc 呼出し</param>
    /// <returns>全ての error を source の行に帰属できれば不在(できなければ最初の理由)</returns>
    private static string? Rejecting(
        Build failed,
        out IReadOnlyCollection<CompilerTask> invocations
    )
    {
        var rejecting = new Dictionary<CompilerTask, (string Directory, HashSet<string> Sources)>();
        invocations = rejecting.Keys;
        // BuildError は MSBuild の error の記録ではなく StructuredLogger が失敗した build に足す要約
        var errors = failed.FindChildrenRecursive<Error>(error => error is not BuildError);
        return errors.Count == 0
            ? "失敗した build に error の記録が無い"
            : errors
                .Select(error => Unattributable(error, rejecting))
                .FirstOrDefault(reason => reason is not null);
    }

    /// <summary>error を記録した csc 呼出しについて成功した無変異の対照にも同じ project と引数の列で記録されていることの確認</summary>
    /// <param name="invocations">error を記録した csc 呼出し</param>
    /// <param name="control">同じ配置で成功した無変異の build</param>
    /// <returns>全て対照と一致すれば不在(確認できなければ理由)</returns>
    private static string? Changed(IReadOnlyCollection<CompilerTask> invocations, Build control)
    {
        if (!control.Succeeded)
        {
            return "無変異の対照の build が成功していない";
        }

        var unconfirmed = invocations
            .Select(task =>
                (task.GetNearestParent<Project>().ProjectFile, task.CommandLineArguments)
            )
            .ToHashSet();
        control.VisitAllChildren<CompilerTask>(task =>
        {
            if (task.Name == "Csc" && task.GetNearestParent<Project>() is { } project)
            {
                unconfirmed.Remove((project.ProjectFile, task.CommandLineArguments));
            }
        });
        return unconfirmed.Count == 0
            ? null
            : $"{unconfirmed.First().ProjectFile} の compiler 呼出しが無変異の対照と異なる";
    }

    /// <summary>error 一件を csc に渡した source の行への診断として帰属できない理由</summary>
    /// <param name="error">MSBuild が記録した error</param>
    /// <param name="rejecting">error を記録した csc とその source の絶対 path の集合</param>
    /// <returns>帰属できれば不在</returns>
    private static string? Unattributable(
        Error error,
        Dictionary<CompilerTask, (string Directory, HashSet<string> Sources)> rejecting
    )
    {
        if (error.GetNearestParent<CompilerTask>() is not { } task)
        {
            return $"task の外の error: {Describe(error)}";
        }

        if (!rejecting.TryGetValue(task, out var entry))
        {
            if (CscCommandLine.Parse(task) is not var (invocation, _))
            {
                return $"{task.Name} task の error を compiler の呼出しに帰属できない: {Describe(error)}";
            }
            entry = (Path.GetDirectoryName(invocation.ProjectFile)!, Sources(invocation));
            rejecting.Add(task, entry);
        }

        return
            error.LineNumber > 0
            && !string.IsNullOrEmpty(error.File)
            && entry.Sources.Contains(Path.GetFullPath(error.File, entry.Directory))
            ? null
            : $"compiler に渡した source の行を指さない error: {Describe(error)}";
    }

    /// <summary>csc 呼出しに渡した source の絶対 path の集合</summary>
    private static HashSet<string> Sources(CscInvocation invocation)
    {
        var directory = Path.GetDirectoryName(invocation.ProjectFile)!;
        return CSharpCommandLineParser
            .Default.Parse(invocation.Arguments, directory, sdkDirectory: null)
            .SourceFiles.Select(file => Path.GetFullPath(file.Path, directory))
            .ToHashSet(RecordedBuild.Paths);
    }

    /// <summary>理由に添える error の一行の表現</summary>
    private static string Describe(Error error) =>
        $"{error.Code} {error.File}({error.LineNumber}): {error.Text}";

    /// <summary>binlog の読み取り(無いか読めなければ不在)</summary>
    internal static Build? Read(string binlog)
    {
        if (!File.Exists(binlog))
        {
            return null;
        }

        try
        {
            return BinaryLog.ReadBuild(binlog);
        }
        catch (Exception error)
            when (error is IOException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
