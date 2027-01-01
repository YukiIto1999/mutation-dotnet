namespace Mutation.Domain;

/// <summary>
/// worker process を起動する実体
/// host 実行体と worker assembly の組
/// </summary>
/// <remarks>
/// MTP のテスト実行体ではテストの runtimeconfig を使いその他の worker は自身の runtimeconfig を使う構成
/// 走行では一度だけ決めた組を再利用の同一性の捕捉と worker の起動の両方へ受け渡し
/// 同じ値なので捕捉した実体と実行した実体は一致
/// </remarks>
/// <param name="ExecutablePath">worker を起動する host 実行体の絶対 path</param>
/// <param name="DllPath">worker assembly の絶対 path</param>
public sealed record WorkerHost(string ExecutablePath, string DllPath)
{
    /// <summary>指定された走行だけのプロトコル証跡の保存先</summary>
    public string? EvidenceDirectory { get; init; }

    /// <summary>子 process にだけ渡す MTP 通信用の一時設定</summary>
    internal KeyValuePair<string, string>? PipeEnvironment { get; init; }

    /// <summary>Linux の strict MTP で対象 DLL を本来の配備先にマウントする bwrap の絶対 path</summary>
    internal string? TestDeploymentMount { get; init; }
}
