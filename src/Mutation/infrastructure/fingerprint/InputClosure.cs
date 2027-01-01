using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure;

/// <summary>mutant の判定を決める入力の閉包を内容 hash で表した記述</summary>
/// <remarks>
/// 確かめられない入力が一つでもあれば閉包の同一性を示せないので返すのは記述でなくその入力
/// その結果は呼び出し側での再利用の根拠から除外
/// 内容を持たない socket・名前付き pipe・指す先の無い link は名指しした入力なら確かめられないもの
/// これらが directory の中にあるだけなら記述に入れるのは種類か指す先
/// 閉包に入れない test project の外の file・network・時刻
/// </remarks>
internal static class InputClosure
{
    /// <summary>test assembly の directory に置かれた全 file を内容 hash で表した記述</summary>
    /// <remarks>
    /// 対象に含めるのは test assembly・依存する assembly・deps と runtimeconfig・設定と test data の file
    /// directory は名前による除外なし
    /// 除外対象は engine 自身が成果物を書く directory に限定
    /// その内容は test の実行が決めるものではなく走行のたびに変化
    /// </remarks>
    /// <param name="testAssemblyPath">test assembly の絶対 path</param>
    /// <param name="ownedDirectory">engine 自身が成果物を書く directory の絶対 path</param>
    /// <param name="hashOf">file の絶対 path から内容の hash への対応</param>
    /// <returns>path と内容 hash の列の記述か確かめられなかった directory か file</returns>
    public static Result<string, UnverifiedInput> TestClosure(
        string testAssemblyPath,
        string ownedDirectory,
        Func<string, Result<string, UnverifiedInput>> hashOf
    )
    {
        if (IsUnder(ownedDirectory, testAssemblyPath))
        {
            return Result.Failed(
                new UnverifiedInput(
                    testAssemblyPath,
                    $"engine が成果物を書く {ownedDirectory} の中にある"
                )
            );
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(testAssemblyPath))!;
        return FilesUnder(directory).IsFailed(out var unverified, out var files)
            ? unverified
            : Describe(
                files.Where(path => !IsUnder(ownedDirectory, path)).Order(StringComparer.Ordinal),
                path => ContentOf(path, hashOf)
            );
    }

    /// <summary>engine と compiler と binlog の解釈の assembly・worker の実体・runtime の版の記述</summary>
    /// <remarks>
    /// host 実行体が worker assembly を開くことで worker が起動
    /// host は worker assembly の directory にある runtimeconfig と deps と依存 assembly から実行環境を決定
    /// そのためこの directory の全 file と host 実行体を worker の実体として収録
    /// deployed output の持ち主である directory を使い依存の一覧は組み直さない方式
    /// 既定の worker は engine と別の worker/ に置くので worker の directory は engine の依存を含まない構成
    /// engine 側の assembly として名指しで含めるのは compile の入力を binlog から読む StructuredLogger
    /// 同じく名指しで含めるのは engine が結果の型に使う TypeModeling
    /// </remarks>
    /// <param name="worker">worker を起動する host 実行体と worker assembly の所在</param>
    /// <returns>runtime の版に実体の path と内容 hash の列を添えた記述か確かめられなかった実体</returns>
    public static Result<string, UnverifiedInput> DescribeToolchain(WorkerHost worker)
    {
        string[] assemblies =
        [
            typeof(InputClosure).Assembly.Location,
            typeof(Microsoft.CodeAnalysis.SyntaxTree).Assembly.Location,
            typeof(CSharpCommandLineParser).Assembly.Location,
            typeof(Microsoft.Build.Logging.StructuredLogger.BinaryLog).Assembly.Location,
            typeof(TypeModeling.Domain.Result).Assembly.Location,
        ];
        string[] named = [worker.ExecutablePath, worker.DllPath, .. assemblies];
        if (Array.Find(named, path => !Path.IsPathRooted(path)) is { } unrooted)
        {
            return Result.Failed(
                new UnverifiedInput(unrooted, "絶対 path でなく、起動する実体を決められない")
            );
        }

        if (
            Describe(named, HashOf).IsFailed(out var unverified, out var engine)
            || FilesUnder(Path.GetDirectoryName(worker.DllPath)!)
                .IsFailed(out unverified, out var deployed)
            || Describe(deployed.Order(StringComparer.Ordinal), path => ContentOf(path, HashOf))
                .IsFailed(out unverified, out var workerFiles)
        )
        {
            return unverified;
        }

        return Result.Succeeded(
            string.Join(
                '\n',
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.RuntimeIdentifier,
                RuntimeInformation.OSDescription,
                engine + workerFiles
            )
        );
    }

    /// <summary>file の path と内容 hash の一行ずつの記述</summary>
    /// <param name="paths">記述する file の絶対 path</param>
    /// <param name="hashOf">file の絶対 path から内容の hash への対応</param>
    /// <returns>記述か最初に確かめられなかった file</returns>
    public static Result<string, UnverifiedInput> Describe(
        IEnumerable<string> paths,
        Func<string, Result<string, UnverifiedInput>> hashOf
    )
    {
        var builder = new StringBuilder();
        foreach (var path in paths)
        {
            if (hashOf(path).IsFailed(out var unverified, out var hash))
            {
                return unverified;
            }

            builder.Append(path).Append(':').Append(hash).Append('\n');
        }

        return Result.Succeeded(builder.ToString());
    }

    /// <summary>文字列の SHA-256 の 16 進表記</summary>
    /// <param name="text">hash する文字列</param>
    /// <returns>16 進の hash</returns>
    public static string Sha256Of(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>directory の下の全 file の絶対 path</summary>
    /// <param name="directory">列挙する directory の絶対 path</param>
    /// <returns>順不同の絶対 path の列か列挙できなかった directory</returns>
    private static Result<string[], UnverifiedInput> FilesUnder(string directory)
    {
        try
        {
            return Result.Succeeded(
                Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new UnverifiedInput(directory, exception.Message));
        }
    }

    /// <summary>directory の中にあるだけの file について求める内容の hash か内容を持たない場合の種類か指す先</summary>
    /// <remarks>
    /// テストが残した socket や指す先の無い link はどの test から見ても読める内容を持たないもの
    /// 他の全ての入力が同じ対象ではそれを理由に同一性を失わせない扱い
    /// </remarks>
    /// <param name="path">列挙した file の絶対 path</param>
    /// <param name="hashOf">file の絶対 path から内容の hash への対応</param>
    /// <returns>内容を見分ける記述か内容があるのに確かめられなかった file</returns>
    private static Result<string, UnverifiedInput> ContentOf(
        string path,
        Func<string, Result<string, UnverifiedInput>> hashOf
    )
    {
        var content = hashOf(path);
        if (!content.IsFailed(out _, out _))
        {
            return content;
        }

        if (FileStamps.SpecialKind(path) is { } kind)
        {
            return Result.Succeeded($"special:{kind}");
        }

        return
            FileStamps.Of(path) == FileStamp.Missing && new FileInfo(path).LinkTarget is { } target
            ? Result.Succeeded($"link:{target}")
            : content;
    }

    /// <summary>
    /// path が directory の下にあるかの判定
    /// directory 自身や名前の似た別の directory は対象外
    /// </summary>
    private static bool IsUnder(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>file 内容の SHA-256</summary>
    /// <param name="path">file の path</param>
    /// <returns>
    /// 16 進の hash か読めなかった理由
    /// 通常の file でないものは開くと止まり得るので開かずに失敗
    /// </returns>
    internal static Result<string, UnverifiedInput> HashOf(string path)
    {
        if (FileStamps.SpecialKind(path) is { } kind)
        {
            return Result.Failed(
                new UnverifiedInput(path, $"通常の file でなく {kind} で、内容を読めない")
            );
        }

        try
        {
            using var stream = File.OpenRead(path);
            return Result.Succeeded(Convert.ToHexString(SHA256.HashData(stream)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new UnverifiedInput(path, exception.Message));
        }
    }
}
