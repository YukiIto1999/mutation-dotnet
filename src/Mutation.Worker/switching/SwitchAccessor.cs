using System.Reflection;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>変異 assembly 内の切替クラスへの反射経由の操作</summary>
public sealed class SwitchAccessor
{
    /// <summary>切替クラスの完全名</summary>
    private const string SwitchTypeName = "MutationInjected.MutantSwitch";

    /// <summary>Activate への束ね</summary>
    private readonly Action<int, long> activate;

    /// <summary>StartCoverage への束ね</summary>
    private readonly Action startCoverage;

    /// <summary>DrainHits への束ね</summary>
    private readonly Func<int[]> drainHits;

    /// <summary>DrainStaticHits への束ね</summary>
    private readonly Func<int[]> drainStaticHits;

    /// <summary>TakeHitCount への束ね</summary>
    private readonly Func<long> takeHitCount;

    /// <summary>TakeHitLimitTripped への束ね</summary>
    private readonly Func<bool> takeHitLimitTripped;

    /// <summary>活性の変異の枝へ入ったかの取り出しの束縛</summary>
    private readonly Func<bool> takeReached;

    /// <summary>実行中のテスト文脈に到達を帰属できる対象の観測口</summary>
    internal Action<Action<int, bool>?>? ObserveHits { get; }

    /// <summary>MutantCount への束ね</summary>
    private readonly Func<int> mutantCount;

    /// <summary>
    /// 切替クラスが持つ変異の総数
    /// 変異の連番は変異の総数より小さい値
    /// 元の assembly での変異の総数は 0
    /// </summary>
    internal int MutantCount => mutantCount();

    /// <summary>起動時の指示でこの assembly の変異が活性化済みならその連番(対照なら負)</summary>
    internal int? Preactivated { get; }

    /// <summary>変異 assembly の切替クラスの static method への束ね</summary>
    /// <param name="type">MutantSwitch の型</param>
    /// <param name="instruction">起動時に従ったはずの指示</param>
    private SwitchAccessor(Type type, string instruction)
    {
        var instructed = Bind<Func<string>>(type, "Instructed")();
        if (instructed != instruction)
        {
            throw new InvalidOperationException(
                $"{type.Assembly.Location} の切替クラスへの起動時の指示は「{instruction}」のはずなのに、「{instructed}」に従っている"
            );
        }

        activate = Bind<Action<int, long>>(type, "Activate");
        startCoverage = Bind<Action>(type, "StartCoverage");
        drainHits = Bind<Func<int[]>>(type, "DrainHits");
        drainStaticHits = Bind<Func<int[]>>(type, "DrainStaticHits");
        takeHitCount = Bind<Func<long>>(type, "TakeHitCount");
        takeHitLimitTripped = Bind<Func<bool>>(type, "TakeHitLimitTripped");
        takeReached = Bind<Func<bool>>(type, "TakeReached");
        mutantCount = Bind<Func<int>>(type, "MutantCount");
        ObserveHits = type.GetMethod("ObserveHits", BindingFlags.Public | BindingFlags.Static)
            ?.CreateDelegate<Action<Action<int, bool>?>>();
        Preactivated = InjectionContract.Activated(instruction);
    }

    /// <summary>切替クラスのない元の assembly に対する何も観測しない操作の構築</summary>
    private SwitchAccessor()
    {
        activate = (_, _) => { };
        startCoverage = () => { };
        drainHits = () => [];
        drainStaticHits = () => [];
        takeHitCount = () => 0;
        takeHitLimitTripped = () => false;
        takeReached = () => false;
        mutantCount = () => 0;
    }

    /// <summary>読み込んだ assembly に応じた切替クラスへの操作の束ね</summary>
    /// <remarks>
    /// 切替クラスのない assembly の受け入れは元の assembly の対照を明示した場合に限定
    /// 通常の起動で切替クラスがなければ被覆を空と見せずに失敗させる処理
    /// 対照を明示したのに切替クラスがあれば変異 assembly を対照と取り違えているので失敗させる処理
    /// 切替クラスが指示に従っていなければ活性化していない変異の実行を生存と見せずに失敗させる処理
    /// </remarks>
    /// <param name="loadedAssembly">差し替え対象として読み込んだ assembly</param>
    /// <param name="instruction">
    /// 切替クラスが起動時に従ったはずの指示
    /// 切替コードのない元の assembly を使う対照では不在
    /// </param>
    /// <returns>
    /// 切替クラスへの操作
    /// 元の assembly の対照では何も観測しない操作
    /// </returns>
    public static SwitchAccessor Bind(Assembly loadedAssembly, string? instruction)
    {
        var type = loadedAssembly.GetType(SwitchTypeName);
        if (type is null)
        {
            return instruction is null
                ? new SwitchAccessor()
                : throw new InvalidOperationException(
                    $"{loadedAssembly.FullName} に MutantSwitch がない"
                );
        }

        return instruction is null
            ? throw new InvalidOperationException(
                $"元の assembly の対照を求めたのに、MutantSwitch を含む {loadedAssembly.Location} を読み込んだ"
            )
            : new SwitchAccessor(type, instruction);
    }

    /// <summary>指定した変異の活性化と probe 上限の設定</summary>
    /// <param name="mutantId">活性化する変異の連番(負なら全て不活性)</param>
    /// <param name="hitLimit">probe 呼び出し回数の上限</param>
    public void Activate(int mutantId, long hitLimit) => activate(mutantId, hitLimit);

    /// <summary>
    /// 要求した変異での実行の始まり
    /// 起動時に活性化済みなら対象の状態をそのまま使う実行
    /// </summary>
    /// <param name="request">変異の実行の要求</param>
    internal void BeginRun(WorkerRequest.Run request)
    {
        if (Preactivated is not { } active)
        {
            activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        }
        else if (active != request.MutantId)
        {
            throw new InvalidOperationException(
                $"変異 {active} を活性化して起動した worker に、変異 {request.MutantId} の実行を求めた"
            );
        }
    }

    /// <summary>
    /// 要求した変異での実行の終わり
    /// 共有する worker では全ての変異を不活性に戻す処理
    /// </summary>
    internal void EndRun()
    {
        if (Preactivated is null)
            activate(-1, long.MaxValue);
    }

    /// <summary>被覆収集モードへの切替</summary>
    public void StartCoverage() => startCoverage();

    /// <summary>観測済みの変異連番の取り出しと消去</summary>
    /// <returns>前回の取り出し以降に観測した変異の連番</returns>
    public int[] DrainHits() => drainHits();

    /// <summary>static 初期化中に観測した変異連番の取り出しと消去</summary>
    /// <returns>前回の取り出し以降に static 初期化中に観測した変異の連番</returns>
    public int[] DrainStaticHits() => drainStaticHits();

    /// <summary>probe 呼び出し回数の取り出しと零への戻し</summary>
    /// <returns>前回の取り出し以降の probe 呼び出し回数</returns>
    public long TakeHitCount() => takeHitCount();

    /// <summary>probe 上限超過が起きたかの取り出しと消去</summary>
    /// <returns>前回の取り出し以降に上限超過が起きていれば真</returns>
    public bool TakeHitLimitTripped() => takeHitLimitTripped();

    /// <summary>直前の活性化以後に活性の変異の枝へ入ったかの取り出しと消去</summary>
    /// <returns>枝へ一度でも入ったなら真</returns>
    public bool TakeReached() => takeReached();

    /// <summary>切替クラスの static method への delegate の束ね</summary>
    private static TDelegate Bind<TDelegate>(Type type, string name)
        where TDelegate : Delegate
    {
        var method =
            type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"MutantSwitch に {name} がない");
        return method.CreateDelegate<TDelegate>();
    }
}
