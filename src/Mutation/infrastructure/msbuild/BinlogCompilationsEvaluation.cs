using System.Collections;
using Microsoft.Build.Framework;
using Mutation.Domain;

namespace Mutation.Infrastructure.Msbuild;

internal static partial class BinlogCompilations
{
    /// <summary>対象の特定に使う値(project の評価一件分)</summary>
    /// <param name="File">評価した project の絶対 path</param>
    /// <param name="Properties">対象の特定に使う property(名前の大小は区別なし)</param>
    /// <param name="References">ProjectReference に並べた project の絶対 path</param>
    private sealed record Evaluation(
        string File,
        IReadOnlyDictionary<string, string> Properties,
        IReadOnlyList<string> References
    )
    {
        /// <summary>対象の特定に使う property の名前</summary>
        private static readonly HashSet<string> PropertyNames = new(
            StringComparer.OrdinalIgnoreCase
        )
        {
            "TargetFramework",
            "TargetFrameworks",
            "TargetFrameworkVersion",
            "TargetPath",
            "TargetRefPath",
            "IsTestingPlatformApplication",
            "IsTestProject",
            "DesignTimeBuild",
            "SkipCompilerExecution",
        };

        /// <summary>
        /// この評価の Csc task が compiler を起動するかどうかを示す値
        /// design-time の評価では引数だけを記録し assembly の書き出しはなし
        /// </summary>
        public bool RunsCompiler => !IsTrue("DesignTimeBuild") && !IsTrue("SkipCompilerExecution");

        /// <summary>
        /// この評価が示す target framework の列
        /// 内側の評価は一つ
        /// 外側の評価は TargetFrameworks の全て
        /// </summary>
        public string[] DeclaredFrameworks =>
            (
                Value("TargetFramework")
                ?? Value("TargetFrameworks")
                ?? Value("TargetFrameworkVersion")
                ?? ""
            ).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>この評価の project がテストならそのテストを走らせる runner</summary>
        private NativeRunner? TestRunner
        {
            get
            {
                if (IsTrue("IsTestingPlatformApplication"))
                {
                    return NativeRunner.TestingPlatformApplication;
                }
                return IsTrue("IsTestProject") ? NativeRunner.Vstest : null;
            }
        }

        /// <summary>評価の終わりの event から対象の特定に使う property と参照だけを残した評価</summary>
        /// <param name="file">評価した project の完全修飾の path</param>
        /// <param name="evaluated">評価の終わりの event</param>
        /// <returns>project の絶対 path を持つ評価</returns>
        public static Evaluation Of(string file, ProjectEvaluationFinishedEventArgs evaluated)
        {
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (
                var (name, value) in evaluated.Properties
                    as IEnumerable<KeyValuePair<string, string>>
                    ?? []
            )
            {
                if (PropertyNames.Contains(name))
                {
                    properties[name] = value;
                }
            }

            return new Evaluation(
                Path.GetFullPath(file),
                properties,
                ReferencePaths(file, evaluated.Items)
            );
        }

        /// <summary>この評価の compile と評価が示す出力をまとめた記録</summary>
        /// <param name="invocation">CoreCompile が起動した csc</param>
        /// <returns>target framework と配備先を添えた compile の記録</returns>
        public RecordedCompilation Compiled(CscInvocation invocation) =>
            new(
                invocation,
                Value("TargetFramework") ?? Value("TargetFrameworkVersion") ?? "",
                PathOf("TargetPath"),
                PathOf("TargetRefPath")
            )
            {
                TestRunner = TestRunner,
            };

        /// <summary>評価が ProjectReference に並べた project の絶対 path</summary>
        private static string[] ReferencePaths(string file, IEnumerable? items)
        {
            var directory = Path.GetDirectoryName(file)!;
            return
            [
                .. (items ?? Array.Empty<object>())
                    .OfType<DictionaryEntry>()
                    .Where(entry =>
                        entry.Key is string name
                        && string.Equals(
                            name,
                            "ProjectReference",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    .Select(entry => entry.Value)
                    .OfType<ITaskItem>()
                    .Select(item =>
                        Path.GetFullPath(
                            item.ItemSpec.Replace('\\', Path.DirectorySeparatorChar),
                            directory
                        )
                    ),
            ];
        }

        /// <summary>空でない property の値(無ければ不在)</summary>
        private string? Value(string name) =>
            Properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : null;

        /// <summary>有効と評価された property か</summary>
        private bool IsTrue(string name) =>
            string.Equals(Value(name), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>path を表す property の値を project directory を基準にした絶対 path に変換したもの(無ければ不在)</summary>
        private string? PathOf(string name) =>
            Value(name) is { } value ? Path.GetFullPath(value, Path.GetDirectoryName(File)!) : null;
    }
}
