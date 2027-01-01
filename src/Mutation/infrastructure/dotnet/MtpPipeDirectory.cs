using System.Text;
using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>長い一時 path を使う環境で MTP の Unix domain socket だけを収める走行専用 directory</summary>
internal sealed class MtpPipeDirectory : IDisposable
{
    /// <summary>MTP の Unix domain socket の directory を決める環境変数</summary>
    private const string EnvironmentVariable = "TESTINGPLATFORM_PIPE_DIRECTORY";

    /// <summary>MTP が socket 名を加えるための path の余白を保つ上限</summary>
    private const int MaxTempDirectoryBytes = 64;

    /// <summary>MTP のために作った directory</summary>
    private readonly string path;

    private MtpPipeDirectory(string path) => this.path = path;

    /// <summary>MTP の子 process だけに渡す directory の指定</summary>
    public KeyValuePair<string, string> EnvironmentEntry => new(EnvironmentVariable, path);

    /// <summary>MTP の pipe の既定 path が長すぎる Unix でだけ行う専用 directory の作成</summary>
    /// <remarks>明示された MTP の pipe の directory とプロセスの TMPDIR は変更対象外</remarks>
    /// <param name="runner">テスト assembly を生成した評価で選んだ実行方式</param>
    /// <returns>走行終了時に除去する専用 directory</returns>
    public static MtpPipeDirectory? CreateIfNeeded(NativeRunner? runner)
    {
        if (
            runner != NativeRunner.TestingPlatformApplication
            || OperatingSystem.IsWindows()
            || Environment.GetEnvironmentVariable(EnvironmentVariable) is not null
            || Encoding.UTF8.GetByteCount(Path.GetTempPath()) <= MaxTempDirectoryBytes
        )
        {
            return null;
        }

        return new MtpPipeDirectory(SocketDirectory.Create("mtp", MaxTempDirectoryBytes));
    }

    /// <inheritdoc />
    public void Dispose() => _ = TestLeftovers.TryDiscard(path);
}
