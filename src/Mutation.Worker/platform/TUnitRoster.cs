using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Mutation.Protocol;
using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>実行フィルタで落ちるテストを含む TUnit の発見名簿との照合</summary>
public sealed class TUnitRoster(MethodInfo register, PropertyInfo current, PropertyInfo tests,
    PropertyInfo metadata, PropertyInfo details, PropertyInfo id, PropertyInfo attributes, PropertyInfo classType, Type explicitType)
{
    private readonly Dictionary<Type, bool> explicitClasses = [];

    /// <summary>テスト実行体自身が参照する TUnit の公開契約との束縛</summary>
    /// <param name="assembly">実行するテスト assembly</param>
    /// <returns>実行直前の発見名簿を読める場合の照合手段</returns>
    public static TUnitRoster? Bind(Assembly assembly)
    {
        var references = assembly.GetReferencedAssemblies();
        if (Array.Find(references, reference => reference.Name == "TUnit.Engine") is not { } engine ||
            Array.Find(references, reference => reference.Name == "TUnit.Core") is not { } coreName)
        {
            return null;
        }
        var core = Assembly.Load(coreName);
        var release = Assembly.Load(engine).GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (release is not ("1.53.0.0" or "1.76.0.0")
            || core.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version != release)
        {
            return null;
        }
        var register = core.GetType("TUnit.Core.SourceRegistrar")?.GetMethod("RegisterGlobalInitializer", [typeof(Func<Task>)]);
        var discovery = core.GetType("TUnit.Core.TestDiscoveryContext");
        var current = discovery?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        var tests = discovery?.GetProperty("AllTests");
        var metadata = core.GetType("TUnit.Core.TestContext")?.GetProperty("Metadata");
        var details = metadata?.PropertyType.GetProperty("TestDetails");
        var id = details?.PropertyType.GetProperty("TestId");
        var attributes = details?.PropertyType.GetProperty("AttributesByType");
        var classType = details?.PropertyType.GetProperty("ClassType");
        var explicitType = core.GetType("TUnit.Core.ExplicitAttribute");
        return register is { IsStatic: true } && current is not null && tests is not null && metadata is not null
            && details is not null && id?.PropertyType == typeof(string)
            && explicitType is not null && attributes?.PropertyType == typeof(IReadOnlyDictionary<Type, IReadOnlyList<Attribute>>)
            && classType?.PropertyType == typeof(Type)
            ? new TUnitRoster(register, current, tests, metadata, details, id, attributes, classType, explicitType) : null;
    }

    /// <summary>個別テストの本体を実行中の非同期文脈から読み取る UID</summary>
    /// <remarks>
    /// TUnit は Before(Assembly)・Before(Class)・Before(Test) の hook の間も、TestContext.Current に最初か次のテストの文脈を置く。
    /// 開始の時刻が無いか終了の時刻がある文脈は、本体の外の hook とみなし持ち主なしにする。到達は特定のテストに帰属させず、全テストの実行で判定する。
    /// 1.53 と 1.76 の TestContext.Execution(ITestExecution)はどちらも TestStart と TestEnd を持つ
    /// </remarks>
    public Func<string?>? BindOwner()
    {
        var type = id.Module.Assembly.GetType("TUnit.Core.TestContext");
        var getter = type?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        var execution = type?.GetProperty("Execution");
        var start = execution?.PropertyType.GetProperty("TestStart");
        var end = execution?.PropertyType.GetProperty("TestEnd");
        if (type is null || getter?.PropertyType != type || start?.PropertyType != typeof(DateTimeOffset?)
            || end?.PropertyType != typeof(DateTimeOffset?) || !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            return null;
        }

        var context = Expression.Variable(type);
        var state = Expression.Property(context, execution!);
        var uid = Expression.Property(Expression.Property(Expression.Property(context, metadata), details), id);
        var outsideBody = Expression.OrElse(
            Expression.ReferenceEqual(context, Expression.Constant(null, type)),
            Expression.OrElse(
                Expression.Equal(Expression.Property(state, start), Expression.Constant(null, typeof(DateTimeOffset?))),
                Expression.NotEqual(Expression.Property(state, end), Expression.Constant(null, typeof(DateTimeOffset?)))));
        return Expression.Lambda<Func<string?>>(Expression.Block([context],
            Expression.Assign(context, Expression.Property(null, getter)),
            Expression.Condition(outsideBody, Expression.Constant(null, typeof(string)), uid))).Compile();
    }

    /// <summary>fixture 実行前の発見名簿と同じ session の結果を結び付けた走査</summary>
    /// <param name="expected">元の対照で発見した名簿</param>
    /// <param name="execute">照合する session の実行要求</param>
    /// <param name="stream">照合結果を待つ同じ実行の途中報告先</param>
    /// <returns>名簿の一致を確認した実行観測</returns>
    internal PlatformRun Observe(IReadOnlyList<string> expected, Func<PlatformRun> execute, PlatformMatrixStream? stream = null)
    {
        string? defect = "TUnit did not publish its pre-filter discovery roster";
        Func<Task> capture = () =>
        {
            if (current.GetValue(null) is { } context && tests.GetValue(context) is IEnumerable discovered)
            {
                defect = Compare(expected, discovered);
            }
            Volatile.Read(ref stream)?.Roster(defect);
            return Task.CompletedTask;
        };
        register.Invoke(null, [capture]);
        PlatformRun run;
        try
        {
            run = execute();
        }
        finally
        {
            Interlocked.Exchange(ref stream, null);
        }
        return defect is null ? run : run with { Faults = [.. run.Faults, defect] };
    }

    /// <summary>実行対象の絞り込み前に確定した UID 集合の照合</summary>
    /// <remarks>
    /// 選択のない session で TUnit が走らせない明示テストは名簿の外に置く。
    /// TUnit 自身の判別で明示テストのものが名簿にあるか、通常テストのものが名簿に無ければ、名簿の除外と TUnit の判別が食い違っている
    /// </remarks>
    /// <param name="expected">元の対照の名簿</param>
    /// <param name="discovered">TUnit が現在の session で発見したテスト</param>
    /// <returns>名簿不一致の理由。一致時は不在</returns>
    private string? Compare(IReadOnlyList<string> expected, IEnumerable discovered)
    {
        var remaining = expected.ToHashSet(StringComparer.Ordinal);
        foreach (var item in discovered)
        {
            var test = details.GetValue(metadata.GetValue(item));
            if (id.GetValue(test) is not string uid)
            {
                return "test without a UID in the TUnit discovery roster";
            }
            if ((attributes.GetValue(test) is IReadOnlyDictionary<Type, IReadOnlyList<Attribute>> byType && byType.ContainsKey(explicitType))
                || (classType.GetValue(test) is Type type && IsExplicitClass(type)))
            {
                if (remaining.Contains(uid))
                {
                    return $"explicit test UID '{uid}' in the roster of ordinary tests";
                }
                continue;
            }
            if (!remaining.Remove(uid))
            {
                return "unexpected or duplicate test UID in the TUnit discovery roster";
            }
        }
        return remaining.Count == 0 ? null : $"missing test UID '{remaining.First()}' in the TUnit discovery roster";
    }

    private bool IsExplicitClass(Type type)
    {
        if (!explicitClasses.TryGetValue(type, out var found))
        {
            explicitClasses[type] = found = type.IsDefined(explicitType, inherit: true);
        }
        return found;
    }

    /// <summary>同じテスト文脈を引き継いだ複数の task が通過した変異</summary>
    internal sealed class ContextHits
    {
        private readonly object gate = new();
        private HashSet<int>? hits;
        private HashSet<int>? statics;
        private long probes;

        public void Record(int site, bool inStatic)
        {
            lock (gate)
            {
                if (inStatic) (statics ??= []).Add(site);
                else (hits ??= []).Add(site);
                probes++;
            }
        }

        public WorkerTestResult Result(PlatformEvent update, string status, double fallbackMs)
        {
            lock (gate)
                return new WorkerTestResult(update.Uid, update.DisplayName, update.DurationMs ?? fallbackMs, status == WorkerContract.StatusPassed,
                    hits?.ToArray() ?? [], probes, statics?.ToArray() ?? [], status);
        }

        public void CopyTo(HashSet<int> ambient)
        {
            lock (gate)
            {
                if (hits is not null) ambient.UnionWith(hits);
                if (statics is not null) ambient.UnionWith(statics);
            }
        }

        public (int[] Hits, int[] Statics, long Probes) Snapshot()
        {
            lock (gate)
                return (hits?.ToArray() ?? [], statics?.ToArray() ?? [], probes);
        }
    }
}
