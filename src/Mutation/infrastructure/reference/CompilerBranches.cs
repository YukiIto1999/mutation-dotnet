using System.Text.RegularExpressions;
using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

/// <summary>元の build の対象の csc の起動と、その source の file 名を受け取った他の task</summary>
/// <param name="Compiler">dotnet で実行する csc の dll の path</param>
/// <param name="Invocation">対象の csc の引数と project</param>
/// <param name="Sources">csc に渡した source の絶対 path</param>
/// <param name="Readers">対象の csc と file 名だけを使う SDK の task の外で、file 名に触れた target か task の表示。file 名ごと</param>
internal sealed record CompilerSite(
    string Compiler,
    CscInvocation Invocation,
    IReadOnlySet<string> Sources,
    IReadOnlyDictionary<string, string> Readers
)
{
    /// <summary>csc の作業 directory。MSBuild が task を実行する project の directory</summary>
    public string Directory => Path.GetDirectoryName(Invocation.ProjectFile)!;
}

/// <summary>元の build の csc を、編集した文書だけが異なる同じ入力で起動する compiler の分岐の準備と判定</summary>
/// <remarks>
/// 拒否を確定するのは、csc が終了コード 1 で終わり、全ての error が csc に渡した source の行を指す場合に限る。
/// csc の前に対象の source を読む target や task があると、通常の build の csc の入力は元の build と変わり得る。
/// そこで binlog の target の実行の記録で対象の source の file 名に触れた節点を調べ、file 名だけを使う SDK の task のほかにあれば分岐しない。
/// 記録に file 名を残さずに source を読む処理は見つけられない
/// </remarks>
internal static partial class CompilerBranches
{
    /// <summary>source の file 名を受け取っても内容を読まない SDK の task</summary>
    private static readonly HashSet<string> NameOnly = new(StringComparer.Ordinal)
    {
        "CheckForDuplicateItems", "Hash", "GenerateMSBuildEditorConfigFile", "AssignLinkMetadata", "Microsoft.Build.Tasks.Git.GetUntrackedFiles",
    };

    /// <summary>SDK の target が source の file 名で作り、内容を読まない task だけに渡す item の種類</summary>
    private static readonly HashSet<string> NameOnlyItems = new(StringComparer.Ordinal) { "CoreCompileCache" };

    /// <summary>元の build の binlog からの、対象の csc の起動と source の file 名に触れた target と task の特定</summary>
    /// <param name="original">作業領域での元の build の成果</param>
    /// <returns>特定できた分岐の場所か、特定できない理由</returns>
    internal static (CompilerSite? Site, string Reason) Locate(ReferenceBuild original) => Locate(original.BinlogPath, original.Sut);

    /// <summary>build の binlog からの、対象の csc の起動と source の file 名に触れた target と task の特定</summary>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <returns>特定できた場所か、特定できない理由</returns>
    internal static (CompilerSite? Site, string Reason) Locate(string binlogPath, CscInvocation sut)
    {
        if (ReferenceCompilerErrors.Read(binlogPath) is not { } build)
        {
            return (null, "元の build の binlog を読めない");
        }

        var compilers = new List<(CompilerTask Task, CscInvocation Invocation, string? Compiler)>();
        build.VisitAllChildren<CompilerTask>(task =>
        {
            if (BinlogCompilations.CompilerInvocationOf(task) is { } found && Same(found.Invocation, sut))
            {
                compilers.Add((task, found.Invocation, found.Compiler));
            }
        });
        if (compilers is not [var (compilerTask, invocation, compiler)])
        {
            return (null, $"対象の csc 呼出しを一つに特定できない ({compilers.Count} 件)");
        }

        if (Dll(compiler) is not { } dll)
        {
            return (null, $"csc の実行 file '{compiler}' の dll が無い");
        }

        var directory = Path.GetDirectoryName(invocation.ProjectFile)!;
        var sources = CSharpCommandLineParser.Default.Parse(invocation.Arguments, directory, sdkDirectory: null)
            .SourceFiles.Select(file => Path.GetFullPath(file.Path, directory))
            .ToHashSet(RecordedBuild.Paths);
        var names = sources.Select(path => Path.GetFileName(path)).ToHashSet(StringComparer.Ordinal);
        var readers = new Dictionary<string, string>(StringComparer.Ordinal);
        build.VisitAllChildren<Target>(target => Scan(target, target.Name, compilerTask, names, readers));
        return (new CompilerSite(dll, invocation, sources, readers), "");
    }

    /// <summary>target の実行の記録のうち、対象の csc と file 名だけを使う task の外で source の file 名に触れた節点の記録</summary>
    /// <remarks>skip した target の条件の評価や、item の追加、task の引数・metadata・出力を含む</remarks>
    private static void Scan(TreeNode node, string owner, CompilerTask compiler, HashSet<string> names, Dictionary<string, string> readers)
    {
        foreach (var child in node.Children)
        {
            if (child == compiler || child is Target || (child is CompilerTask { Name: var name } && NameOnly.Contains(name))
                || (child is AddItem { Name: var item } && NameOnlyItems.Contains(item)))
            {
                continue;
            }

            var reader = child is CompilerTask task ? $"{task.Name} task" : $"{owner} target";
            Record(Text(child), names, reader, readers);
            if (child is TreeNode branch)
            {
                Scan(branch, child is CompilerTask ? reader : owner, compiler, names, readers);
            }
        }
    }

    /// <summary>この文書の編集を分岐で確かめられない理由。確かめられれば不在</summary>
    /// <param name="site">分岐の場所</param>
    /// <param name="document">作業領域での文書の絶対 path</param>
    /// <returns>理由か不在</returns>
    internal static string? Unbranchable(CompilerSite site, string document)
    {
        if (!site.Sources.Contains(document))
        {
            return "編集した文書が対象の csc の source に無い";
        }

        return site.Readers.TryGetValue(Path.GetFileName(document), out var reader) ? $"{reader} が編集した文書の file 名に触れる" : null;
    }

    /// <summary>分岐した csc の終わり方からの判定</summary>
    /// <remarks>error は末尾の出力でなく、<see cref="IsError"/> で集めた全ての行から読む</remarks>
    /// <param name="site">分岐の場所</param>
    /// <param name="exit">csc の子 process の終わり方と出力</param>
    /// <returns>拒否、受け入れ、確定できない理由のいずれか</returns>
    internal static CompilerBranch Judge(CompilerSite site, ChildExit exit)
    {
        if (exit.ExitCode is not { } code)
        {
            return new CompilerBranch.Unavailable($"csc が正常に終わらない: {exit.StartFailure ?? (exit.TimedOut ? "期限切れ" : "取り消し")}");
        }

        if (code == 0)
        {
            return new CompilerBranch.Compiled();
        }

        if (code != 1 || exit.Kept is not { } kept)
        {
            return new CompilerBranch.Unavailable($"csc の終了コード {code} か error の行の数で全ての error を確かめられない");
        }

        var errors = kept.Select(line => line.TrimEnd('\r')).Where(IsError).ToArray();
        if (errors.FirstOrDefault(line => !Positioned(site, line)) is { } stray)
        {
            return new CompilerBranch.Unavailable($"csc に渡した source の行を指さない error: {stray}");
        }

        return errors.Length == 0
            ? new CompilerBranch.Unavailable("csc が error を出さずに失敗した")
            : new CompilerBranch.Rejected(string.Join(Environment.NewLine, errors.Take(5)));
    }

    /// <summary>error の行が csc に渡した source の行を指すか</summary>
    private static bool Positioned(CompilerSite site, string line) =>
        PositionedError().Match(line) is { Success: true } match
        && site.Sources.Contains(Path.GetFullPath(match.Groups["file"].Value, site.Directory));

    /// <summary>binlog の二つの csc 呼出しが同じ project と出力か</summary>
    private static bool Same(CscInvocation found, CscInvocation sut) =>
        RecordedBuild.Paths.Equals(found.ProjectFile, sut.ProjectFile) && RecordedBuild.Paths.Equals(found.OutputPath, sut.OutputPath);

    /// <summary>記録された csc の実行 file に対応する dll。無ければ不在</summary>
    private static string? Dll(string? compiler)
    {
        if (compiler is null)
        {
            return null;
        }

        var dll = compiler.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? compiler : compiler + ".dll";
        return File.Exists(dll) ? dll : null;
    }

    /// <summary>節点が持つ文字列。item の名前と message の本文、metadata と property の値</summary>
    private static string? Text(BaseNode node) =>
        node switch
        {
            NameValueNode pair => pair.Value,
            TextNode text => text.Text,
            NamedNode named => named.Name,
            _ => null,
        };

    /// <summary>文字列が source の file 名を path の区切りで含めば、その file 名を受け取った task として記録</summary>
    private static void Record(string? text, HashSet<string> names, string task, Dictionary<string, string> readers)
    {
        if (text is null || !text.Contains(".cs", StringComparison.Ordinal))
        {
            return;
        }

        foreach (var name in names.Where(name => !readers.ContainsKey(name) && Mentions(text, name)))
        {
            readers[name] = task;
        }
    }

    /// <summary>文字列が file 名を前後の区切りつきで含むか</summary>
    private static bool Mentions(string text, string name)
    {
        for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            var end = at + name.Length;
            if ((at == 0 || !IsNamePart(text[at - 1])) && (end == text.Length || !IsNamePart(text[end])))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>file 名の一部になり得る文字か</summary>
    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.';

    /// <summary>csc が出力する error の行か</summary>
    /// <param name="line">出力の一行</param>
    /// <returns>error の行なら true</returns>
    internal static bool IsError(string line) => ErrorLine().IsMatch(line);

    /// <summary>csc が出力する error の行</summary>
    [GeneratedRegex(@"(^|: )error [A-Za-z]+[0-9]*: ")]
    private static partial Regex ErrorLine();

    /// <summary>source の位置を持つ csc の error の行</summary>
    [GeneratedRegex(@"^(?<file>.+?)\((?<line>[0-9]+),(?<column>[0-9]+)(,[0-9]+,[0-9]+)?\): error [A-Za-z]+[0-9]*: ")]
    private static partial Regex PositionedError();
}
