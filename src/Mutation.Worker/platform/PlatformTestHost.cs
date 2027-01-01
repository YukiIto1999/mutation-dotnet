using System.Reflection;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform の実行体を自 process で server mode として繰り返し起動するホスト</summary>
/// <remarks>
/// テストの一意識別子は server mode の node の uid
/// 成功・失敗は終了コードでなく node ごとの実行状態から判定
/// 実行体が自 process に残ったまま戻らなければ以後の指示を失敗にして worker の作り直しに委ねる処理
/// </remarks>
public sealed partial class PlatformTestHost : ITestHost
{
    /// <summary>テスト実行体の entry point</summary>
    private readonly MethodInfo entryPoint;

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>テスト assembly の絶対 path</summary>
    private readonly string testAssembly;

    /// <summary>発見の子 process にも読み込ませる対象 DLL</summary>
    private readonly string targetPath;

    /// <summary>毎回の実行に付ける共通引数</summary>
    private readonly string[] commonArguments;

    /// <summary>選択前の発見名簿との照合に対応するテスト基盤</summary>
    private readonly TUnitRoster? nativeRoster;

    /// <summary>
    /// 選択なしの全件 session を名簿の実行に使える基盤
    /// trait で除くテストがあれば選択なしの session は除いたテストも走らせるため不在
    /// </summary>
    private readonly TUnitRoster? unfilteredRoster;

    /// <summary>発見した名簿から除くテストの trait の条件</summary>
    private readonly IReadOnlyList<ExcludedTrait> exclusion;

    /// <summary>名簿から除く TUnit の明示テストの判別(TUnit のテストでなければ不在)</summary>
    private readonly TUnitExplicit? explicitTests;

    /// <summary>発見順の uid・uid から発見したテストへの対応・trait で除いた件数(初回の参照まで不在)</summary>
    private (
        IReadOnlyList<string> Order,
        Dictionary<string, DiscoveredTest> ById,
        int Excluded
    )? index;

    /// <summary>以前の session の実行体が戻らず残っているときの理由(健全なら不在)</summary>
    private string? stuck;

    /// <summary>
    /// 証明付き共有実行の session に付ける引数
    /// session の中を直列にできない基盤では不在
    /// </summary>
    private readonly string[]? serialArguments;

    /// <summary>証明付き共有実行の単位の実行</summary>
    private readonly UnitWalk units;

    private PlatformTestHost(
        MethodInfo entryPoint,
        SwitchAccessor accessor,
        string testAssembly,
        string targetPath,
        PlatformFlavor flavor,
        string resultsDirectory,
        WalkState walk,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        this.entryPoint = entryPoint;
        this.accessor = accessor;
        this.testAssembly = testAssembly;
        this.targetPath = targetPath;
        nativeRoster = TUnitRoster.Bind(entryPoint.Module.Assembly);
        explicitTests = TUnitExplicit.Bind(entryPoint.Module.Assembly);
        this.exclusion = exclusion;
        unfilteredRoster = exclusion.Count == 0 ? nativeRoster : null;
        commonArguments =
        [
            "--no-ansi",
            "--results-directory",
            resultsDirectory,
            .. flavor.CommonArguments,
        ];
        serialArguments = flavor.SerialArguments is { } serial
            ? [.. commonArguments, .. serial]
            : null;
        units = new UnitWalk(
            accessor,
            walk,
            Unit,
            flavor.DiscoversOncePerProcess ? new UnitHooks(Prime, nativeRoster?.BindOwner()) : null
        );
    }

    /// <summary>assembly の読込先の差し替えと実行体の入口の取得によるホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="resultsDirectory">実行体が成果物を書く directory</param>
    /// <param name="instruction">
    /// 対象の切替クラスが起動時に従ったはずの指示
    /// 切替コードのない元の assembly を使う対照では不在
    /// </param>
    /// <param name="exclusion">発見した名簿から除くテストの trait の条件</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static PlatformTestHost Open(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName,
        string resultsDirectory,
        string? instruction,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        var mutatedAssembly = HostEnvironment.Prepare(
            testAssembly,
            mutatedDirectory,
            targetAssemblyName
        );
        if (
            HostEnvironment.RunsInTestDeployment
            && (
                mutatedAssembly.Location
                    != Path.Combine(
                        Path.GetDirectoryName(testAssembly)!,
                        targetAssemblyName + ".dll"
                    )
                || mutatedAssembly.ManifestModule.ModuleVersionId
                    != HostEnvironment
                        .OfFile(Path.Combine(mutatedDirectory, targetAssemblyName + ".dll"))
                        .Mvid
            )
        )
        {
            throw new InvalidOperationException(
                $"テストの配備先に指定した対象 DLL が読み込まれていない: {mutatedAssembly.Location}"
            );
        }
        var entryPoint = HostEnvironment.OpenPlatformEntry(testAssembly);
        var accessor = SwitchAccessor.Bind(mutatedAssembly, instruction);
        Environment.SetEnvironmentVariable("TESTINGPLATFORM_TELEMETRY_OPTOUT", "1");
        Directory.CreateDirectory(resultsDirectory);
        var flavor = PlatformFlavor.Detect(Path.GetDirectoryName(testAssembly)!);
        var walk = new WalkState(() => new StateFingerprint(testAssembly, targetAssemblyName));
        return new PlatformTestHost(
            entryPoint,
            accessor,
            testAssembly,
            mutatedAssembly.Location,
            flavor,
            resultsDirectory,
            walk,
            exclusion
        );
    }

    /// <summary>実行時の全テストを UID 付きで通知し選択なしの session の名簿が対照の名簿と一致する TUnit ホストかどうかを示す値</summary>
    internal bool SupportsUnfilteredRoster => unfilteredRoster is not null;

    /// <inheritdoc />
    public IReadOnlyList<string> Discover() => Index().Order;

    /// <inheritdoc />
    public int Excluded => Index().Excluded;

    /// <inheritdoc />
    public void Dispose() { }

    /// <summary>
    /// 発見済みテストの索引
    /// 初回だけ子 process で発見し TUnit の明示テストと trait の除外の条件に一致するテストを除く処理
    /// uid の重複があれば失敗させる処理
    /// </summary>
    /// <remarks>
    /// 通常の起動で走るテストに揃えた名簿
    /// 明示テストと除いたテストは対照でも変異の検査でも実行対象外
    /// </remarks>
    private (
        IReadOnlyList<string> Order,
        Dictionary<string, DiscoveredTest> ById,
        int Excluded
    ) Index() =>
        index ??= TestSelection.Index(
            PlatformDiscovery
                .List(testAssembly, targetPath, commonArguments)
                .Where(test => explicitTests?.Marks(test) != true),
            t => t.Uid,
            t => t.Traits,
            exclusion
        );
}
