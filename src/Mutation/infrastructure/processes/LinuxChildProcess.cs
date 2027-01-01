using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Mutation.Infrastructure.Processes;

/// <summary>Linux の専用 process group に残る子孫だけを停止する起動</summary>
/// <remarks>自ら別の process group に移る子孫は対象外</remarks>
internal static class LinuxChildProcess
{
    /// <summary>Linux で SIGKILL を受けた監視 process の終了コード</summary>
    public const int KilledExitCode = 128 + 9;

    /// <summary>
    /// 親の制御 pipe の閉鎖か root の終了で専用 group を停止する監視
    /// root の終了コードを第一引数の file へ書いてからの group の停止
    /// </summary>
    // group 番号の再利用があり得るため外部 process からの番号指定による signal は不可
    // 終了コードを出力の pipe で返すと出力の読み手の遅れや group の外へ移った子孫による pipe の保持で受け取りに失敗
    private const string Supervisor = """
        exit_file=$1
        shift
        owns_group() {
            IFS= read -r stat </proc/self/stat || return 1
            set -f
            IFS=' '
            set -- ${stat##*) }
            [ "${3-}" = "$$" ] && [ "${4-}" = "$$" ]
        }
        if ! set +m || ! owns_group || ! command kill -0 0; then
            printf '%s\n' 'Cannot establish a private Linux process group' >&2
            exit 125
        fi
        exec 3<&0
        (
            IFS= read -r stop || :
            command kill -KILL 0
        ) <&3 3<&- &
        exec 3<&-
        command "$@" </dev/null 2>&1
        printf '%s\n' "$?" >"$exit_file"
        command kill -KILL 0
        exit 125
        """;

    /// <summary>監視の専用 session で root を起動する準備</summary>
    /// <param name="exitFile">
    /// 監視が root の終了コードを書く file の絶対 path
    /// 呼び出し側は書き込み先を作らずにこの値を渡し後で書き込み先を削除
    /// </param>
    /// <returns>root の実行 file と引数を末尾へ追加する起動情報</returns>
    public static ProcessStartInfo StartInfo(string exitFile) =>
        new(FindSetsid(Environment.GetEnvironmentVariable("PATH") ?? ""))
        {
            RedirectStandardInput = true,
            StandardInputEncoding = Encoding.ASCII,
            ArgumentList = { "--", "/bin/sh", "-c", Supervisor, "mutation-child", exitFile },
        };

    /// <summary>
    /// 監視を起動する setsid の探索
    /// 相対の directory は対象の作業 directory の file を拾い得るので探索の対象外
    /// </summary>
    /// <param name="searchPath">PATH と同じ形で並ぶ探索対象の directory の列</param>
    /// <returns>最初に見つけた setsid の絶対 path</returns>
    /// <exception cref="FileNotFoundException">絶対 path のどの directory にも無い</exception>
    internal static string FindSetsid(string searchPath)
    {
        foreach (var directory in searchPath.Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }
            var path = Path.Combine(directory, "setsid");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("setsid was not found in an absolute PATH directory.");
    }

    /// <summary>監視が書いた root の終了コードの取得</summary>
    /// <param name="exitFile">起動時に渡した終了コードの file</param>
    /// <returns>root の終了コード(監視が書く前に止まったなら不在)</returns>
    public static int? ReadExitCode(string exitFile)
    {
        try
        {
            return int.TryParse(
                File.ReadAllText(exitFile).AsSpan().TrimEnd('\n'),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var code
            )
                ? code
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>制御 pipe を閉じた後の監視の停止の確認</summary>
    /// <remarks>
    /// 専用の thread での同期の待ち
    /// thread pool の継続で待つと負荷の高い機械で pool が詰まったときに終わっている監視を上限の内に見つけられない問題
    /// </remarks>
    /// <param name="process">専用 group の監視 process</param>
    /// <param name="control">親だけが持つ制御 pipe の書き口</param>
    /// <param name="grace">監視による停止を待つ上限</param>
    /// <returns>監視が SIGKILL で終了した場合に true</returns>
    public static async Task<bool> StopAsync(Process process, StreamWriter control, TimeSpan grace)
    {
        await control.DisposeAsync().ConfigureAwait(false);
        return await Task
            .Factory.StartNew(
                () => process.WaitForExit(grace) && process.ExitCode == KilledExitCode,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            )
            .ConfigureAwait(false);
    }
}
