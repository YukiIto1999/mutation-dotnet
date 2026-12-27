using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

/// <summary>この process が worker を起動するときの既定の host の決定</summary>
/// <remarks>
/// worker は CLI と同じ directory ではなく、その下の <see cref="DirectoryName"/> に自分の deps と runtimeconfig と依存 assembly ごと置く配置の前提
/// 配置は src/Mutation.Worker/MutationWorkerPayload.targets が build と publish と tool package の出力で同じに作る。CLI の依存と worker の依存が同じ directory で混ざらない
/// 平坦な配置への後退は持たない。worker が無ければ起動の失敗として走行が止まり、再利用の同一性も捕捉できず不在になる
/// </remarks>
public static class DefaultWorkerHost
{
    /// <summary>CLI の directory から見た worker の配置 directory の名前。MutationWorkerPayload.targets の MutationWorkerDirectoryName と同じ値</summary>
    public const string DirectoryName = "worker";

    /// <summary>worker assembly の file 名</summary>
    private const string DllFileName = "Mutation.Worker.dll";

    /// <summary>この process の環境と配置から決めた host 実行体と worker assembly の組</summary>
    /// <remarks>明示した host を優先し、apphost 自身を dotnet host として再起動しない。別の worker を使う呼び出し側は WorkerRuns へ WorkerHost を直接渡す</remarks>
    /// <returns>走行の間使う host。環境を読むのはここだけで、読んだ後の値は変わらない</returns>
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
