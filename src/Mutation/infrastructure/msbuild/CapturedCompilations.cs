using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Application;
using Mutation.Domain;
using System.Runtime.CompilerServices;
using System.Text.Json;
using StructuredTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog の評価と csc 呼出しと CompilerCaptures の間の写像</summary>
/// <remarks>評価の指紋は global property と評価の全 property と全 item の構造の hash 列の区切りで別の評価が同じ記述になることはない</remarks>
internal static class CapturedCompilations
{
    /// <summary>読んだ binlog ごとの compiler の実体の記述 同じ compiler を project ごとに読み直さないため</summary>
    private static readonly ConditionalWeakTable<Build, Dictionary<string, CompilerIdentity?>> Compilers = new();

    /// <summary>通常の build で実行した一つの compiler 呼出しの保存</summary>
    public static void Save(Build build, Project project, CscInvocation invocation, string? compilerPath, string store)
    {
        if (project.FindTarget("CoreCompile") is not { } target || Evaluation(build, project, target, store, invocation) is not { } evaluation)
        {
            return;
        }

        var compiler = compilerPath is not null && CompilerCaptures.IsUnderSdk(compilerPath, evaluation.SdkRoot)
            ? Identify(build, compilerPath)
            : null;
        CompilerCaptures.Save(store, evaluation, compiler, invocation);
    }

    /// <summary>compile を省かれた project 一件の 記録した csc 呼出しの照合</summary>
    /// <param name="build">現在の build の binlog</param>
    /// <param name="project">CoreCompile が省かれた project の node</param>
    /// <param name="target">当該評価の CoreCompile の node</param>
    /// <param name="store">記録の置き場</param>
    /// <param name="refresh">通常の SDK 評価として個別に Clean できる欠落</param>
    /// <returns>現在の評価と閉包と成果物が記録と一致すれば記録した csc 呼出し 一致を示せなければ不在</returns>
    public static CscInvocation? Recover(Build build, Project project, Target target, string store, out ProjectRefresh? refresh)
    {
        refresh = null;
        if (!target.Succeeded || target.FindFirstChild<StructuredTask>(_ => true) is not null
            || Evaluation(build, project, target, store) is not { } evaluation)
        {
            return null;
        }

        var recovered = CompilerCaptures.Recover(store, evaluation,
            path => CompilerCaptures.IsUnderSdk(path, evaluation.SdkRoot) ? Identify(build, path) : null);
        if (recovered is null && project.GlobalProperties is { Count: > 0 } globals
            && globals.All(pair => IsSupportedGlobal(pair.Key, pair.Value))
            && CompilerCaptures.HasKnownBuildSteps(evaluation))
        {
            refresh = new ProjectRefresh(evaluation.ProjectFile, evaluation.TargetFramework, new Dictionary<string, string>(globals, StringComparer.OrdinalIgnoreCase));
        }
        return recovered;
    }

    /// <summary>個別 Clean の同じ評価へリテラルとして渡せる global property の識別</summary>
    private static bool IsSupportedGlobal(string key, string value) =>
        key is "Configuration" or "Platform" or "TargetFramework" or "NuGetInteractive" or "UseSharedCompilation" or "UseRazorBuildServer"
        && value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    /// <summary>project の node の評価の記述 評価か property か item が binlog に無ければ不在</summary>
    /// <param name="build">project の評価を収めた binlog</param>
    /// <param name="project">評価を参照する project の node</param>
    /// <param name="coreCompile">SDK の compiler 入口を判定する target の node</param>
    /// <param name="store">SDK 外の analyzer が無効にした記録の置き場</param>
    /// <param name="saving">今回の実 compiler 呼び出し。照合時は不在</param>
    /// <returns>記録に使える評価の記述 対応を示せなければ不在</returns>
    private static CompileEvaluation? Evaluation(Build build, Project project, Target coreCompile, string store, CscInvocation? saving = null)
    {
        if (build.FindEvaluation(project.EvaluationId) is not { } evaluation
            || evaluation.FindChild<Folder>("Items") is not { } items
            || evaluation.GetProperties() is not { Count: > 0 } properties
            || !IsOrdinaryCompiler(properties)
            || !properties.TryGetValue("NetCoreRoot", out var sdkRoot)
            || string.IsNullOrWhiteSpace(sdkRoot)
            || string.IsNullOrWhiteSpace(evaluation.TargetFramework)
            || !CompilerCaptures.IsUnderSdk(coreCompile.SourceFilePath, sdkRoot))
        {
            return null;
        }

        var projectFile = Path.GetFullPath(project.ProjectFile);
        if (saving is not null && HasExternalAnalyzer(saving.Arguments, sdkRoot))
        {
            CompilerCaptures.Discard(store, CompilerCaptures.KeyOf(projectFile, evaluation.Configuration ?? "", evaluation.Platform ?? "", evaluation.TargetFramework));
            return null;
        }

        var directory = Path.GetDirectoryName(projectFile) ?? "";
        if (PathProperty(properties, "IntermediateOutputPath", directory) is not { } intermediate)
        {
            return null;
        }
        var generatedProgram = string.Equals(properties.GetValueOrDefault("GenerateProgramFile"), "true", StringComparison.OrdinalIgnoreCase)
            ? PathProperty(properties, "GeneratedProgramFile", directory)
            : null;

        var description = new EvaluationDescription(
            Sorted(project.GlobalProperties ?? new Dictionary<string, string>()),
            Sorted(properties),
            ItemsOf(items, generatedProgram, directory)
        );
        string[] buildFiles =
        [
            .. evaluation
                .GetAllImportsTransitive()
                .Select(import => import.ImportedProjectFilePath)
                .OfType<string>()
                .Select(path => Path.GetFullPath(path, directory))
                .Prepend(projectFile)
                .Distinct(StringComparer.Ordinal),
        ];
        return new CompileEvaluation(
            projectFile,
            evaluation.Configuration ?? "",
            evaluation.Platform ?? "",
            evaluation.TargetFramework ?? "",
            InputClosure.Sha256Of(JsonSerializer.Serialize(description)),
            buildFiles,
            PathProperty(properties, "ProjectAssetsFile", directory),
            PathProperty(properties, "TargetPath", directory),
            sdkRoot,
            HasValue(properties, "PreBuildEvent") || HasValue(properties, "PostBuildEvent"),
            PathProperty(properties, "TargetRefPath", directory),
            Path.Combine(intermediate, $"{Path.GetFileName(projectFile)}.CoreCompileInputs.cache")
        );
    }

    /// <summary>全評価項目を指紋化する前に外部 analyzer の存在が確定する実引数の識別</summary>
    private static bool HasExternalAnalyzer(IReadOnlyList<string> arguments, string sdkRoot)
    {
        var sdk = CompilerCaptures.SdkPrefix(sdkRoot);
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.StartsWith("/analyzer:", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("-analyzer:", StringComparison.OrdinalIgnoreCase))
            {
                var path = argument[10..].Trim('"');
                if (Path.IsPathFullyQualified(path) && !Path.GetFullPath(path).StartsWith(sdk, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>binlog ごとに一度だけの compiler の実体の記述</summary>
    private static CompilerIdentity? Identify(Build build, string compilerPath)
    {
        var known = Compilers.GetValue(build, _ => new Dictionary<string, CompilerIdentity?>(StringComparer.Ordinal));
        if (!known.TryGetValue(compilerPath, out var identity))
        {
            identity = CompilerCaptures.Identify(compilerPath);
            known[compilerPath] = identity;
        }

        return identity;
    }

    /// <summary>評価の item の種類ごとの 評価順の記述 metadata は名前順</summary>
    private static List<ItemDescription> ItemsOf(Folder items, string? generatedProgram, string directory) =>
    [
        .. items
            .Children.OfType<NamedNode>()
            .Where(kind => !IsEarlyTargetOutput(kind.Name))
            .SelectMany(kind =>
                kind.Children.OfType<Item>()
                    .Where(item => !IsGeneratedProgram(kind, item, generatedProgram, directory))
                    .Select(item => new ItemDescription(
                        kind.Name,
                        item.Name,
                        Sorted(item.Children.OfType<Metadata>().Select(metadata => KeyValuePair.Create(metadata.Name, metadata.Value)))
                    ))
            ),
    ];

    /// <summary>同じ構成への後続の要求の開始時に SDK の早い target の実行時の item が評価の Items folder に混ざる種類の識別</summary>
    /// <remarks>
    /// GetTargetFrameworks の戻り値と _CollectTargetFrameworkForTelemetry の TFTelemetry は 要求の並びしだいで現れたり消えたりする
    /// 選択された参照は SDK の compile 入力集合と参照 assembly の内容から別途照合し TFTelemetry の値は評価の property の写し
    /// </remarks>
    private static bool IsEarlyTargetOutput(string name) =>
        name is "_AdditionalTargetFrameworkInfoPropertyWithValue" or "_TargetFrameworkInfo" or "_ThisProjectBuildMetadata" or "TFTelemetry";

    /// <summary>Test SDK が GenerateProgramFile target で追加する既知の Compile 項目の識別</summary>
    /// <remarks>この実行時の項目の内容と実際の選択は記録した csc 引数と SDK の compile 入力集合で別途照合</remarks>
    private static bool IsGeneratedProgram(NamedNode kind, Item item, string? generatedProgram, string directory) =>
        generatedProgram is not null
        && kind.Name == "Compile"
        && string.Equals(Path.GetFullPath(item.Name.Replace('\\', Path.DirectorySeparatorChar), directory), generatedProgram, StringComparison.Ordinal);

    /// <summary>名前順の名前と値の列</summary>
    private static List<KeyValuePair<string, string>> Sorted(IEnumerable<KeyValuePair<string, string>> pairs) =>
        [.. pairs.OrderBy(pair => pair.Key, StringComparer.Ordinal).ThenBy(pair => pair.Value, StringComparer.Ordinal)];

    /// <summary>property の値の project の directory を基準にした絶対 path 空なら不在</summary>
    private static string? PathProperty(Dictionary<string, string> properties, string name, string directory) =>
        HasValue(properties, name)
            ? Path.GetFullPath(properties[name].Replace('\\', Path.DirectorySeparatorChar), directory)
            : null;

    /// <summary>property が空白でない値を持つか</summary>
    private static bool HasValue(Dictionary<string, string> properties, string name) =>
        properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value);

    /// <summary>設計時 build や compiler の実行を止める評価を記録に使わないための条件</summary>
    internal static bool IsOrdinaryCompiler(Dictionary<string, string> properties) =>
        IsUnsetOrFalse(properties, "DesignTimeBuild") && IsUnsetOrFalse(properties, "SkipCompilerExecution");

    /// <summary>明示的に無効か未指定の評価 property の判定</summary>
    private static bool IsUnsetOrFalse(Dictionary<string, string> properties, string name) =>
        !HasValue(properties, name) || string.Equals(properties[name], "false", StringComparison.OrdinalIgnoreCase);
}

/// <summary>評価の指紋の元になる構造</summary>
/// <param name="GlobalProperties">名前順の global property</param>
/// <param name="Properties">名前順の評価の全 property</param>
/// <param name="Items">種類ごとの評価順の全 item</param>
internal sealed record EvaluationDescription(
    IReadOnlyList<KeyValuePair<string, string>> GlobalProperties,
    IReadOnlyList<KeyValuePair<string, string>> Properties,
    IReadOnlyList<ItemDescription> Items
);

/// <summary>評価の item 一件</summary>
/// <param name="Type">item の種類</param>
/// <param name="Include">item の値</param>
/// <param name="Metadata">名前順の metadata</param>
internal sealed record ItemDescription(string Type, string Include, IReadOnlyList<KeyValuePair<string, string>> Metadata);
