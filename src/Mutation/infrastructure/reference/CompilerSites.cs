using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TypeModeling.Domain;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

/// <summary>
/// 元の build における対象の csc の起動
/// その source の file 名を受け取った他の task
/// </summary>
/// <param name="Compiler">dotnet で実行する csc の dll の path</param>
/// <param name="Invocation">対象の csc の引数と project</param>
/// <param name="Sources">csc に渡した source の絶対 path</param>
/// <param name="Readers">project の assembly を作る csc と file 名だけを使う SDK の task の外で file 名に触れた target か task の表示(file 名ごと)</param>
internal sealed record CompilerSite(
    string Compiler,
    CscInvocation Invocation,
    IReadOnlySet<string> Sources,
    IReadOnlyDictionary<string, string> Readers
);

/// <summary>
/// 元の build における対象の csc の場所
/// 編集した文書を compiler の検査器に任せられるかの判定
/// </summary>
/// <remarks>
/// csc の前に対象の source を読む target や task があると通常の build の csc の入力が元の build と変わる可能性
/// そこで binlog に記録された target の実行から対象の source の file 名に触れた節点を調査
/// file 名だけを使う SDK の task のほかに該当する節点があれば検査器に任せない方針
/// project の assembly を作る csc は除外
/// 対象でない csc が同じ文書を読むときは検査器がその出力も作り直す仕組み
/// 記録に file 名を残さずに source を読む処理は検出不能
/// </remarks>
internal static class CompilerSites
{
    /// <summary>source の file 名を受け取っても内容を読まない SDK の task</summary>
    private static readonly HashSet<string> NameOnly = new(StringComparer.Ordinal)
    {
        "CheckForDuplicateItems",
        "Hash",
        "GenerateMSBuildEditorConfigFile",
        "AssignLinkMetadata",
        "Microsoft.Build.Tasks.Git.GetUntrackedFiles",
    };

    /// <summary>SDK の target が source の file 名で作って内容を読まない task だけに渡す item の種類</summary>
    private static readonly HashSet<string> NameOnlyItems = new(StringComparer.Ordinal)
    {
        "CoreCompileCache",
    };

    /// <summary>project の assembly を作る SDK の target の名前</summary>
    private const string CompileTarget = "CoreCompile";

    /// <summary>
    /// build の記録に基づく対象の csc の起動の特定
    /// 同じ記録に基づく source の file 名に触れた target と task の特定
    /// </summary>
    /// <param name="build">対象を compile した build の記録</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <returns>特定できた場所か特定できない理由</returns>
    internal static Result<CompilerSite, string> Locate(Build build, CscInvocation sut)
    {
        var compiles = new HashSet<CompilerTask>();
        var compilers = new List<(CscInvocation Invocation, string? Compiler)>();
        build.VisitAllChildren<CompilerTask>(task =>
        {
            if (CscCommandLine.Parse(task) is not { } found)
            {
                return;
            }

            if (task.GetNearestParent<Target>()?.Name == CompileTarget)
            {
                compiles.Add(task);
            }

            if (Same(found.Invocation, sut))
            {
                compilers.Add(found);
            }
        });
        if (compilers is not [var (invocation, compiler)])
        {
            return Result.Failed($"対象の csc 呼出しを一つに特定できない ({compilers.Count} 件)");
        }

        if (Dll(compiler) is not { } dll)
        {
            return Result.Failed($"csc の実行 file '{compiler}' の dll が無い");
        }

        var directory = Path.GetDirectoryName(invocation.ProjectFile)!;
        var sources = CSharpCommandLineParser
            .Default.Parse(invocation.Arguments, directory, sdkDirectory: null)
            .SourceFiles.Select(file => Path.GetFullPath(file.Path, directory))
            .ToHashSet(RecordedBuild.Paths);
        var names = sources
            .Select(path => Path.GetFileName(path))
            .ToHashSet(StringComparer.Ordinal);
        var readers = new Dictionary<string, string>(StringComparer.Ordinal);
        build.VisitAllChildren<Target>(target =>
            Scan(target, $"{target.Name} target", compiles, names, readers)
        );
        return Result.Succeeded(new CompilerSite(dll, invocation, sources, readers));
    }

    /// <summary>target の実行記録のうち project の assembly を作る csc と file 名だけを使う task の外で source の file 名に触れた節点の記録</summary>
    /// <remarks>skip した target の条件の評価と item の追加と task の引数・metadata・出力を含む範囲</remarks>
    /// <param name="node">調べる節点</param>
    /// <param name="owner">節点を持つ target か task の表示</param>
    /// <param name="compiles">project の assembly を作る csc</param>
    /// <param name="names">source の file 名</param>
    /// <param name="readers">file 名ごとに最初に触れた target か task の表示を記録する先</param>
    private static void Scan(
        TreeNode node,
        string owner,
        HashSet<CompilerTask> compiles,
        HashSet<string> names,
        Dictionary<string, string> readers
    )
    {
        foreach (var child in node.Children)
        {
            if (
                child is Target
                || (
                    child is CompilerTask compile
                    && (compiles.Contains(compile) || NameOnly.Contains(compile.Name))
                )
                || (child is AddItem { Name: var item } && NameOnlyItems.Contains(item))
            )
            {
                continue;
            }

            var reader = child is CompilerTask task ? $"{task.Name} task" : owner;
            Record(Text(child), names, reader, readers);
            if (child is TreeNode branch)
            {
                Scan(branch, reader, compiles, names, readers);
            }
        }
    }

    /// <summary>この文書の編集を検査器に任せられない理由(任せられれば不在)</summary>
    /// <param name="site">対象の csc の場所</param>
    /// <param name="document">作業領域での文書の絶対 path</param>
    /// <returns>理由か不在</returns>
    internal static string? Unprobeable(CompilerSite site, string document)
    {
        if (!site.Sources.Contains(document))
        {
            return "編集した文書が対象の csc の source に無い";
        }

        return site.Readers.TryGetValue(Path.GetFileName(document), out var reader)
            ? $"{reader} が編集した文書の file 名に触れる"
            : null;
    }

    /// <summary>binlog の二つの csc 呼出しが同じ project と出力か</summary>
    internal static bool Same(CscInvocation found, CscInvocation sut) =>
        RecordedBuild.Paths.Equals(found.ProjectFile, sut.ProjectFile)
        && RecordedBuild.Paths.Equals(found.OutputPath, sut.OutputPath);

    /// <summary>記録された csc の実行 file に対応する dll(無ければ不在)</summary>
    internal static string? Dll(string? compiler)
    {
        if (compiler is null)
        {
            return null;
        }

        var dll = compiler.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? compiler
            : compiler + ".dll";
        return File.Exists(dll) ? dll : null;
    }

    /// <summary>
    /// 節点が持つ文字列
    /// item の名前と message の本文
    /// metadata と property の値
    /// </summary>
    private static string? Text(BaseNode node) =>
        node switch
        {
            NameValueNode pair => pair.Value,
            TextNode text => text.Text,
            NamedNode named => named.Name,
            _ => null,
        };

    /// <summary>文字列が source の file 名を path の区切りで含めばその file 名を受け取った task として記録</summary>
    private static void Record(
        string? text,
        HashSet<string> names,
        string task,
        Dictionary<string, string> readers
    )
    {
        if (text is null || !text.Contains(".cs", StringComparison.Ordinal))
        {
            return;
        }

        foreach (
            var name in names.Where(name => !readers.ContainsKey(name) && Mentions(text, name))
        )
        {
            readers[name] = task;
        }
    }

    /// <summary>文字列が file 名を前後の区切りつきで含むか</summary>
    private static bool Mentions(string text, string name)
    {
        for (
            var at = text.IndexOf(name, StringComparison.Ordinal);
            at >= 0;
            at = text.IndexOf(name, at + 1, StringComparison.Ordinal)
        )
        {
            var end = at + name.Length;
            if (
                (at == 0 || !IsNamePart(text[at - 1]))
                && (end == text.Length || !IsNamePart(text[end]))
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>file 名の一部になり得る文字か</summary>
    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.';
}
