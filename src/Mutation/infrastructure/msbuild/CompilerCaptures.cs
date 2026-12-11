using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using System.Text.Json;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>実際に走った compile の記録の保存と 後の増分 build で compile を省かれた project への照合</summary>
/// <remarks>
/// 記録は project と構成と platform と TFM ごとの一件 実際の csc 引数と 評価の指紋と 入力の閉包と成果物の内容 hash を持つ
/// 照合は 現在の評価の指紋と 現在の入力の閉包と成果物の内容 hash が記録と一致する場合だけの成立 file の時刻は使わない
/// 閉包は csc 引数が読む全 file と project file と全 import と assets file と compiler の directory の全 file
/// SDK 外の analyzer は generator の有無だけでは未宣言入力の不在を示せないため記録対象外
/// SDK 外で閉じた範囲を示せない build も記録対象外
/// 一致しない記録 無い記録 読めない記録 版の違う記録は 照合の不成立として呼び出し側の再 build へ戻す
/// </remarks>
public static partial class CompilerCaptures
{
    /// <summary>記録の形式の版 形式か閉包の定義を変えたときの更新</summary>
    public const int Version = 2;

    /// <summary>作業 directory の中の記録の置き場</summary>
    /// <param name="workDirectory">binlog を置く作業 directory</param>
    /// <returns>記録の置き場の絶対 path</returns>
    public static string StoreIn(string workDirectory) => Path.Combine(Path.GetFullPath(workDirectory), "compiler-captures");

    /// <summary>実際に走った compile の記録の保存 閉じた範囲と示せない compile と読めない入力では 既存の記録の削除</summary>
    /// <param name="store">記録の置き場</param>
    /// <param name="evaluation">compile した project の評価</param>
    /// <param name="compiler">compile した compiler の実体</param>
    /// <param name="invocation">実際に走った csc 呼出し</param>
    public static void Save(string store, CompileEvaluation evaluation, CompilerIdentity? compiler, CscInvocation invocation)
    {
        var path = PathOf(store, evaluation);
        if (compiler is null || Describe(evaluation, compiler, invocation) is not { } capture)
        {
            Delete(path);
            return;
        }

        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(store);
            File.WriteAllText(temporary, JsonSerializer.Serialize(capture));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Delete(path);
        }
        finally
        {
            Delete(temporary);
        }
    }

    /// <summary>compile を省かれた project の 記録した csc 呼出しの照合</summary>
    /// <param name="store">記録の置き場</param>
    /// <param name="evaluation">現在の build の project の評価</param>
    /// <param name="identify">記録した compiler の実行 file から現在の実体の記述を得る関数</param>
    /// <returns>評価と入力の閉包と成果物が記録と一致すれば記録した csc 呼出し 一致を示せなければ不在</returns>
    public static CscInvocation? Recover(string store, CompileEvaluation evaluation, Func<string, CompilerIdentity?> identify)
    {
        if (Load(PathOf(store, evaluation)) is not { } stored
            || stored.Version != Version
            || stored.Key != KeyOf(evaluation)
            || stored.Evaluation != evaluation.Fingerprint
            || string.IsNullOrEmpty(stored.Compiler)
            || string.IsNullOrEmpty(stored.OutputPath)
            || stored.Arguments is not { Count: > 0 }
            || stored.Arguments.Any(string.IsNullOrEmpty)
            || identify(stored.Compiler) is not { } compiler)
        {
            return null;
        }

        var invocation = new CscInvocation(evaluation.ProjectFile, stored.Arguments, stored.OutputPath);
        return Describe(evaluation, compiler, invocation) is { } current
            && current.Inputs == stored.Inputs
            && current.Outputs == stored.Outputs
            ? invocation
            : null;
    }

    /// <summary>評価と compiler と csc 呼出しからの記録の組み立て 閉じた範囲と示せないか読めない入力があれば不在</summary>
    private static CompileCapture? Describe(CompileEvaluation evaluation, CompilerIdentity compiler, CscInvocation invocation)
    {
        if (!Path.IsPathFullyQualified(invocation.OutputPath)
            || !string.Equals(evaluation.ProjectFile, invocation.ProjectFile, StringComparison.Ordinal)
            || invocation.Arguments.Any(argument => argument.StartsWith('@'))
            || string.IsNullOrEmpty(evaluation.TargetPath))
        {
            return null;
        }

        var baseDirectory = Path.GetDirectoryName(invocation.ProjectFile)!;
        var arguments = CSharpCommandLineParser.Default.Parse(invocation.Arguments, baseDirectory, sdkDirectory: null);
        if (arguments.Errors.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) || !IsClosed(evaluation, arguments, baseDirectory))
        {
            return null;
        }

        var inputs = InputClosure.Describe(InputsOf(evaluation, arguments, invocation, baseDirectory));
        var outputs = InputClosure.Describe(
            new[] { invocation.OutputPath, arguments.OutputRefFilePath, evaluation.TargetPath, evaluation.TargetRefPath }
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(path => Path.GetFullPath(path!, baseDirectory))
                .Distinct(StringComparer.Ordinal)
        );
        return inputs is null || outputs is null
            ? null
            : new CompileCapture(
                Version,
                KeyOf(evaluation),
                evaluation.Fingerprint,
                compiler.Path,
                invocation.Arguments,
                invocation.OutputPath,
                InputClosure.Sha256Of($"{compiler.Digest}\n{JsonSerializer.Serialize(invocation.Arguments)}\n{inputs}"),
                InputClosure.Sha256Of(outputs)
            );
    }

    /// <summary>出力を決める入力の 重複のない並べ替えた絶対 path の列</summary>
    private static IEnumerable<string> InputsOf(
        CompileEvaluation evaluation,
        CSharpCommandLineArguments arguments,
        CscInvocation invocation,
        string baseDirectory
    )
    {
        string?[] single =
        [
            arguments.RuleSetPath,
            arguments.Win32ResourceFile,
            arguments.Win32Icon,
            arguments.Win32Manifest,
            arguments.SourceLink,
            evaluation.AssetsFile,
            evaluation.CompileDependencyCache,
        ];
        return InputClosure
            .CompileInputs(arguments, invocation.Arguments, baseDirectory)
            .Concat(evaluation.BuildFiles)
            .Concat(single.Where(path => !string.IsNullOrEmpty(path)).Select(path => Path.GetFullPath(path!, baseDirectory)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
    }

    /// <summary>記録を見分ける project と構成と platform と TFM</summary>
    private static string KeyOf(CompileEvaluation evaluation) =>
        KeyOf(evaluation.ProjectFile, evaluation.Configuration, evaluation.Platform, evaluation.TargetFramework);

    /// <summary>SDK 評価に対応する保存先の識別子</summary>
    internal static string KeyOf(string project, string configuration, string platform, string framework) =>
        string.Join('\n', project, configuration, platform, framework);

    /// <summary>閉包を確認できなくなった評価の古い記録の無効化</summary>
    internal static void Discard(string store, string key) => Delete(PathOf(store, key));

    /// <summary>記録一件の file の path</summary>
    private static string PathOf(string store, CompileEvaluation evaluation) => PathOf(store, KeyOf(evaluation));

    /// <summary>識別子に対応する記録の path</summary>
    private static string PathOf(string store, string key) => Path.Combine(store, InputClosure.Sha256Of(key) + ".json");

    /// <summary>記録の読込 無いか読めないか解釈できなければ不在</summary>
    private static CompileCapture? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<CompileCapture>(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>記録の削除 消せない記録は照合で版か内容の不一致として扱われる</summary>
    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 消せない記録も照合で閉包が一致しなければ使われない
        }
    }
}
