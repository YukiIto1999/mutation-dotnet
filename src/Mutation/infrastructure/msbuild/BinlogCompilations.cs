using Mutation.Application;
using Mutation.Domain;
using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.CodeAnalysis;
using System.Collections.Frozen;
using StructuredTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog に記録された compile と、project の評価と参照</summary>
/// <param name="Compilations">project の評価ごとの compile。同じ project の target framework ごとに別の要素</param>
/// <param name="Frameworks">project の絶対 path ごとの、build が評価した target framework の集合</param>
/// <param name="References">MSBuild の評価から得た project 参照</param>
/// <param name="UncapturedProjects">記録を補えなかった CoreCompile の評価を持つ project の絶対 path</param>
/// <param name="Refresh">SDK の元の評価として限定した再 build が可能な欠落</param>
/// <param name="CompiledRequired">要求された全評価について実行した通常の SDK compiler の記録があるか</param>
internal sealed record RecordedBuild(
    IReadOnlyList<RecordedCompilation> Compilations,
    IReadOnlyDictionary<string, IReadOnlySet<string>> Frameworks,
    ProjectReferenceGraph References,
    IReadOnlySet<string> UncapturedProjects,
    IReadOnlyList<ProjectRefresh> Refresh,
    bool CompiledRequired
)
{
    /// <summary>評価した project やコンパイラ出力の絶対パスを照合する比較器</summary>
    internal static StringComparer Paths { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>binlog に記録された compiler 呼出しと project 参照の回収</summary>
internal static partial class BinlogCompilations
{
    /// <summary>binlog に記録された全 project の csc 呼び出しと評価の列挙。参照専用 assembly の生成は除く</summary>
    /// <remarks>同じ project を target framework ごとに compile した記録を一つに畳まず、評価が示す target framework と出力を添えて全て残す</remarks>
    /// <param name="binlogPath">読み取る binlog の path</param>
    /// <param name="store">通常の build で実際に走った compile の記録。外部から渡された binlog では不在</param>
    /// <param name="required">今回の実 compile を必要とする評価</param>
    /// <returns>評価ごとの compile と、project ごとの target framework と、project 参照</returns>
    public static RecordedBuild Read(string binlogPath, string? store = null, IReadOnlyList<ProjectRefresh>? required = null)
    {
        var build = BinaryLog.ReadBuild(binlogPath);
        var properties = new EvaluatedProperties(build);
        var compilations = new List<RecordedCompilation>();
        var compiled = new HashSet<(int Evaluation, string Project)>();
        var pending = required?.ToList();
        build.VisitAllChildren<StructuredTask>(task =>
        {
            if (Compilation(task) is not { } found)
            {
                return;
            }
            var evaluated = properties.Of(found.Project.EvaluationId);
            if (!CapturedCompilations.IsOrdinaryCompiler(evaluated))
            {
                return;
            }
            if (pending is { Count: > 0 })
            {
                ConfirmCompile(pending, found.Project, task, found.Compiler, found.Invocation, evaluated);
            }
            compiled.Add((found.Project.EvaluationId, found.Project.ProjectFile));
            compilations.Add(Record(found.Project, found.Invocation, properties));
            if (store is not null)
            {
                CapturedCompilations.Save(build, found.Project, found.Invocation, found.Compiler, store);
            }
        });
        var uncaptured = store is null ? null : RecoverSkipped(build, store, properties, compiled, compilations);
        return new RecordedBuild(
            compilations,
            Frameworks(build, properties),
            new ProjectReferenceGraph(build),
            uncaptured is { Count: > 0 }
                ? uncaptured.Keys.Select(key => Path.GetFullPath(key.Project)).ToHashSet(RecordedBuild.Paths)
                : FrozenSet<string>.Empty,
            compiled.Count > 0 && uncaptured is { Count: > 0 } && uncaptured.Values.All(refresh => refresh is not null)
                ? [.. uncaptured.Values.OfType<ProjectRefresh>()]
                : [],
            pending is not { Count: > 0 } && (required is null || uncaptured is not { Count: > 0 })
        );
    }

    /// <summary>csc の task 一件の呼出し。csc でないか参照専用か出力を特定できなければ不在</summary>
    /// <param name="task">binlog に記録された task</param>
    /// <returns>project の絶対 path と、実行 file 名を除いた引数列と、出力 assembly の path</returns>
    internal static CscInvocation? InvocationOf(StructuredTask task) => Compilation(task)?.Invocation;

    /// <summary>csc の task 一件の呼出しと、記録された実行 file。csc でないか参照専用か出力を特定できなければ不在</summary>
    /// <param name="task">binlog に記録された task</param>
    /// <returns>呼出しと、引数の前に記録された実行 file の path</returns>
    internal static (CscInvocation Invocation, string? Compiler)? CompilerInvocationOf(StructuredTask task) =>
        Compilation(task) is { } found ? (found.Invocation, found.Compiler) : null;

    /// <summary>csc の task 一件の、評価の target framework と出力を添えた compile の記録。csc でないか参照専用なら不在</summary>
    private static (Project Project, CscInvocation Invocation, string? Compiler)? Compilation(StructuredTask task)
    {
        if (task.Name != "Csc" || string.IsNullOrEmpty(task.CommandLineArguments) || task.GetNearestParent<Project>() is not { } project)
        {
            return null;
        }

        return ParseInvocation(project.ProjectFile, task.CommandLineArguments) is { } parsed
            ? (project, parsed.Invocation, parsed.Compiler)
            : null;
    }

    /// <summary>実装アセンブリを出力するコンパイラ呼び出しの復元</summary>
    /// <param name="projectFile">記録されたプロジェクトのパス</param>
    /// <param name="commandLine">Csc タスクが記録したコマンドライン</param>
    /// <returns>出力を特定できた実コンパイルの引数とコンパイラ</returns>
    private static (CscInvocation Invocation, string? Compiler)? ParseInvocation(string projectFile, string commandLine)
    {
        var tokens = CommandLineParser.SplitCommandLineIntoArguments(commandLine, removeHashComments: false).ToList();
        var firstOption = tokens.FindIndex(IsOptionLike);
        string? compiler = firstOption > 0 ? tokens[firstOption - 1] : null;
        if (firstOption > 0)
        {
            tokens.RemoveRange(0, firstOption);
        }
        var arguments = tokens;
        if (arguments.Any(a => a is "/refonly" or "-refonly" or "/refonly+" or "-refonly+"))
        {
            return null;
        }

        var projectDirectory = Path.GetDirectoryName(projectFile) ?? "";
        var output = OutputArgument(arguments, projectDirectory);
        if (output is null)
        {
            return null;
        }

        return (new CscInvocation(Path.GetFullPath(projectFile), arguments, output), compiler);
    }

    /// <summary>実際の compile と、内容の一致を確かめた保存から同じ形式で評価ごとの出力を作る</summary>
    private static RecordedCompilation Record(Project project, CscInvocation invocation, EvaluatedProperties properties) =>
        Record(invocation, properties.Of(project.EvaluationId));

    /// <summary>実コンパイルとその評価から決まる配備先の記録</summary>
    private static RecordedCompilation Record(CscInvocation invocation, Dictionary<string, string> evaluated)
    {
        var projectDirectory = Path.GetDirectoryName(invocation.ProjectFile)!;
        return new RecordedCompilation(
            invocation,
            FrameworkOf(evaluated),
            PathProperty(evaluated, "TargetPath", projectDirectory),
            PathProperty(evaluated, "TargetRefPath", projectDirectory)
        )
        {
            TestRunner = RunnerOf(evaluated),
        };
    }

    /// <summary>テスト assembly を生成した評価による起動方式の識別</summary>
    /// <param name="evaluated">選択した compiler 呼び出しに対応する property</param>
    /// <returns>非テスト project では不在の起動方式</returns>
    private static NativeRunner? RunnerOf(IReadOnlyDictionary<string, string> evaluated)
    {
        if (string.Equals(evaluated.GetValueOrDefault("IsTestingPlatformApplication"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return NativeRunner.TestingPlatformApplication;
        }
        return string.Equals(evaluated.GetValueOrDefault("IsTestProject"), "true", StringComparison.OrdinalIgnoreCase) ? NativeRunner.Vstest : null;
    }

    /// <summary>project ごとの、build が評価した target framework の集合。複数を持つ外側の評価は TargetFrameworks の各要素</summary>
    private static Dictionary<string, IReadOnlySet<string>> Frameworks(Build build, EvaluatedProperties properties) =>
        build
            .EvaluationFolder.Children.OfType<ProjectEvaluation>()
            .Where(evaluation => !string.IsNullOrEmpty(evaluation.ProjectFile))
            .GroupBy(evaluation => Path.GetFullPath(evaluation.ProjectFile), RecordedBuild.Paths)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlySet<string>)group
                    .SelectMany(evaluation => DeclaredFrameworks(properties.Of(evaluation.Id)))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase),
                RecordedBuild.Paths
            );

    /// <summary>評価一件が示す target framework の列。内側の評価は一つ、外側の評価は TargetFrameworks の全て</summary>
    private static string[] DeclaredFrameworks(IReadOnlyDictionary<string, string> evaluated)
    {
        if (Value(evaluated, "TargetFramework") is { } single)
        {
            return [single];
        }

        if (Value(evaluated, "TargetFrameworks") is { } multiple)
        {
            return multiple.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return Value(evaluated, "TargetFrameworkVersion") is { } version ? [version] : [];
    }

    /// <summary>compile した評価の target framework。SDK 形式でなければ TargetFrameworkVersion、どちらも無ければ空</summary>
    private static string FrameworkOf(IReadOnlyDictionary<string, string> evaluated) =>
        Value(evaluated, "TargetFramework") ?? Value(evaluated, "TargetFrameworkVersion") ?? "";

    /// <summary>空でない property の値。無ければ不在</summary>
    private static string? Value(IReadOnlyDictionary<string, string> evaluated, string name) =>
        evaluated.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>path を表す property の、project directory を基準にした絶対 path。無ければ不在</summary>
    private static string? PathProperty(IReadOnlyDictionary<string, string> evaluated, string name, string projectDirectory) =>
        Value(evaluated, name) is { } value ? Path.GetFullPath(value, projectDirectory) : null;

    /// <summary>token が csc のオプションに見えるかの判定。Linux の絶対 path を誤認しない形</summary>
    private static bool IsOptionLike(string token) =>
        token.StartsWith('-')
        || token.StartsWith('@')
        || (token.StartsWith('/') && !token.AsSpan(1).Contains('/'));

    /// <summary>/out: 引数からの出力 path の取り出し。なければ不在</summary>
    private static string? OutputArgument(List<string> arguments, string baseDirectory)
    {
        foreach (var argument in arguments)
        {
            var isOut =
                argument.StartsWith("/out:", StringComparison.Ordinal)
                || argument.StartsWith("-out:", StringComparison.Ordinal);
            if (isOut)
            {
                var value = argument[(argument.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim('"');
                return Path.GetFullPath(value, baseDirectory);
            }
        }

        return null;
    }

    /// <summary>評価ごとの property を一度だけ読んで、名前の大小を区別せずに引く表</summary>
    /// <param name="build">読み取った build</param>
    private sealed class EvaluatedProperties(Build build)
    {
        /// <summary>評価が記録されていないときの空の表</summary>
        private static readonly Dictionary<string, string> None = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>読んだ評価の表</summary>
        private readonly Dictionary<int, Dictionary<string, string>> cache = [];

        /// <summary>評価一件の property の表。評価が記録されていなければ空</summary>
        /// <param name="evaluationId">評価の id</param>
        /// <returns>名前の大小を区別しない property の表</returns>
        public Dictionary<string, string> Of(int evaluationId)
        {
            if (!cache.TryGetValue(evaluationId, out var found))
            {
                found = build.FindEvaluation(evaluationId) is { } evaluation
                    ? new Dictionary<string, string>(evaluation.GetProperties(), StringComparer.OrdinalIgnoreCase)
                    : None;
                cache[evaluationId] = found;
            }

            return found;
        }
    }
}
