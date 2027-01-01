namespace Mutation.Worker;

/// <summary>一変異の run での観測の記録(要求したテストごとの開始・成功・失敗・skip とテスト結果の外の異常)</summary>
/// <remarks>最初の失敗による結末の決定と生存を言うのに要る全テストの成功の確認</remarks>
public sealed class RunObservation
{
    /// <summary>要求したテストの一意識別子の要求順の控え</summary>
    private readonly IReadOnlyList<string> requested;

    /// <summary>要求したテストの一意識別子</summary>
    private readonly HashSet<string> requestedSet;

    /// <summary>失敗したテストの一意識別子の観測順の控え</summary>
    private readonly List<string> failed = [];

    /// <summary>失敗を記録済みのテストの一意識別子</summary>
    private readonly HashSet<string> failedSeen = new(StringComparer.Ordinal);

    /// <summary>成功か失敗の結果まで観測したテストの一意識別子の観測順の控え</summary>
    private readonly List<string> completed = [];

    /// <summary>完了を記録済みのテストの一意識別子</summary>
    private readonly HashSet<string> completedSeen = new(StringComparer.Ordinal);

    /// <summary>成功を観測したテストの一意識別子</summary>
    private readonly HashSet<string> passed = new(StringComparer.Ordinal);

    /// <summary>skip か判定不能の結果を観測したテストの一意識別子</summary>
    private readonly HashSet<string> skipped = new(StringComparer.Ordinal);

    /// <summary>開始か結果を観測したテストの一意識別子</summary>
    private readonly HashSet<string> started = new(StringComparer.Ordinal);

    /// <summary>テスト結果の外で観測した異常の理由</summary>
    private readonly List<string> faults = [];

    /// <summary>要求したテスト列に対する観測の始まり</summary>
    /// <param name="requestedTestIds">要求したテストの一意識別子の列(重複のない検査済みの列)</param>
    public RunObservation(IReadOnlyList<string> requestedTestIds)
    {
        requested = requestedTestIds;
        requestedSet = requestedTestIds.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>最初に失敗したテストの表示名</summary>
    public string? KillerTest { get; private set; }

    /// <summary>最初の失敗が probe 上限超過によるものか</summary>
    public bool HitLimitExceeded { get; private set; }

    /// <summary>失敗した全テストの観測順の一意識別子(先頭が検出テスト)</summary>
    public IReadOnlyList<string> FailedTestIds => failed;

    /// <summary>成功か失敗の結果まで観測した全テストの観測順の一意識別子</summary>
    public IReadOnlyList<string> CompletedTestIds => completed;

    /// <summary>テスト結果の外で観測した異常の理由</summary>
    public IReadOnlyList<string> Faults => faults;

    /// <summary>開始か結果を観測したテストの件数</summary>
    public int StartedTests => started.Count;

    /// <summary>テストの開始ごとに開始の記録の前に呼ぶ処理(不要なら不在)</summary>
    public Action? Starting { get; init; }

    /// <summary>テスト一件の開始の記録</summary>
    /// <param name="testId">開始したテストの一意識別子</param>
    public void Start(string testId)
    {
        if (Requested(testId))
        {
            Starting?.Invoke();
            started.Add(testId);
        }
    }

    /// <summary>テスト一件の成功の記録</summary>
    /// <param name="testId">成功したテストの一意識別子</param>
    public void Pass(string testId)
    {
        if (!Requested(testId))
        {
            return;
        }

        started.Add(testId);
        passed.Add(testId);
        Complete(testId);
    }

    /// <summary>テスト一件の失敗の記録</summary>
    /// <remarks>検出テストと probe 上限超過の有無を決める最初の失敗</remarks>
    /// <param name="testId">失敗したテストの一意識別子</param>
    /// <param name="displayName">失敗したテストの表示名</param>
    /// <param name="hitLimitExceeded">その失敗が probe 上限超過によるものか</param>
    public void Fail(string testId, string displayName, bool hitLimitExceeded)
    {
        if (!Requested(testId))
        {
            return;
        }

        started.Add(testId);
        if (KillerTest is null)
        {
            KillerTest = displayName;
            HitLimitExceeded = hitLimitExceeded;
        }

        if (failedSeen.Add(testId))
        {
            failed.Add(testId);
        }

        Complete(testId);
    }

    /// <summary>テスト一件の skip か判定不能の結果の記録(成功とは数えない結果)</summary>
    /// <param name="testId">skip されたテストの一意識別子</param>
    public void Skip(string testId)
    {
        if (!Requested(testId))
        {
            return;
        }

        started.Add(testId);
        skipped.Add(testId);
    }

    /// <summary>テスト結果の外で観測した異常の記録</summary>
    /// <param name="reason">異常の内容</param>
    public void Fault(string reason) => faults.Add(reason);

    /// <summary>skip の結果を観測した要求テストの要求順の一意識別子</summary>
    /// <returns>成功を確かめられなかった理由が skip であるテスト</returns>
    public IReadOnlyList<string> SkippedTestIds() => requested.Where(skipped.Contains).ToArray();

    /// <summary>成功も失敗も skip も観測しなかった要求テストの要求順の一意識別子</summary>
    /// <returns>結果のないテスト</returns>
    public IReadOnlyList<string> MissingTestIds() =>
        requested
            .Where(id => !passed.Contains(id) && !failedSeen.Contains(id) && !skipped.Contains(id))
            .ToArray();

    /// <summary>
    /// 要求したテストの結果かどうかの判定
    /// 要求外のテストの結果は異常として記録
    /// </summary>
    private bool Requested(string testId)
    {
        if (requestedSet.Contains(testId))
        {
            return true;
        }

        faults.Add($"要求していないテスト {testId} の結果が届いた");
        return false;
    }

    /// <summary>結果まで観測したテストの記録</summary>
    private void Complete(string testId)
    {
        if (completedSeen.Add(testId))
        {
            completed.Add(testId);
        }
    }
}
