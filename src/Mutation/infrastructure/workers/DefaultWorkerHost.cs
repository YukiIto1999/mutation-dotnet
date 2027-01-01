using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

/// <summary>この process が worker を起動するときの既定の host の決定</summary>
/// <remarks>
/// worker は自身の deps と runtimeconfig と依存 assembly ごと置く前提
/// 配置先は CLI と同じ directory ではなくその下の <see cref="DirectoryName"/>
/// 配置を作るのは src/Mutation.Worker/MutationWorkerPayload.targets
/// build と publish と tool package の出力で同じ配置
/// CLI の依存と worker の依存が同じ directory で混ざらない配置
/// 平坦な配置への後退を持たない構成
/// worker が無ければ起動の失敗として走行が止まり再利用の同一性も捕捉できず不在
/// </remarks>
public static class DefaultWorkerHost
{
    /// <summary>
    /// CLI の directory から見た worker の配置 directory の名前
    /// MutationWorkerPayload.targets の MutationWorkerDirectoryName と同じ値
    /// </summary>
    public const string DirectoryName = "worker";

    /// <summary>worker assembly の file 名</summary>
    private const string DllFileName = "Mutation.Worker.dll";

    /// <summary>この process の環境と配置から決めた host 実行体と worker assembly の組</summary>
    /// <remarks>
    /// 明示した host を優先して apphost 自身を dotnet host として再起動しない動作
    /// 別の worker を使う呼び出し側は WorkerRuns へ WorkerHost を直接渡す形
    /// </remarks>
    /// <returns>
    /// 走行の間使う host
    /// 環境を読むのはここだけで読んだ後の値は不変
    /// </returns>
    public static WorkerHost Resolve() =>
        new(
            DotnetHost.Resolve(),
            Path.Combine(AppContext.BaseDirectory, DirectoryName, DllFileName)
        )
        {
            TestDeploymentMount = OperatingSystem.IsLinux()
                ? Environment.GetEnvironmentVariable("MUTATION_MTP_BWRAP")
                : null,
        };
}
