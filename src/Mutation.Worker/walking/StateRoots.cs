using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Mutation.Worker;

/// <summary>状態の指紋の根になる一つの static field</summary>
/// <param name="Name">assembly と型と field の名前による根の名前</param>
/// <param name="Field">読む static field</param>
/// <param name="Owner">field を持つ assembly の側</param>
internal sealed record StateRoot(string Name, FieldInfo Field, StateOwner Owner);

/// <summary>process の状態の指紋の根になる static field の集まり</summary>
/// <remarks>
/// テスト assembly の directory から読み込んだ assembly と変異 assembly で根にするのは全ての型の static field
/// generic 型の static は型引数の組ごとに別なので根にするのは変異 assembly とテスト assembly の metadata に現れる閉じた型
/// 根にできないのは generic の文脈の中や反映だけで閉じる型と thread ごとの static field
/// 根にできないものの状態を通した汚染を見つけるのは順をたどる側の対照
/// 根にしないのはテスト実行の基盤の assembly とテスト assembly だけが使う第三者の library と遅延で埋まるだけの compiler の cache
/// 変異したプログラムにとって参照しない library の static field は直接は書き換えられないもの
/// 対象とテストの assembly は最初の採取で全て読み込み
/// 根を持つ型の初期化子は見つけた時点で値を読む前に実行
/// 後から読み込まれた assembly の根は次の採取から加わり照合では変化として現れるもの
/// </remarks>
/// <param name="testAssembly">テスト assembly の絶対 path</param>
/// <param name="targetAssemblyName">変異 assembly の単純名</param>
internal sealed class StateRoots(string testAssembly, string targetAssemblyName)
{
    /// <summary>テスト実行の基盤として根から外す assembly の名前の接頭辞</summary>
    private static readonly string[] Infrastructure =
    [
        "xunit",
        "Microsoft.TestPlatform",
        "Microsoft.VisualStudio.TestPlatform",
        "Microsoft.CodeCoverage",
        "Microsoft.VisualStudio.CodeCoverage",
        "Microsoft.Testing.",
        "testhost",
        "NuGet.",
    ];

    /// <summary>テスト assembly を置いた directory</summary>
    private readonly string directory =
        Path.GetDirectoryName(Path.GetFullPath(testAssembly)) + Path.DirectorySeparatorChar;

    /// <summary>
    /// 変異 assembly とテスト assembly の単純名
    /// テストの deps.json が project として載せる assembly の単純名
    /// </summary>
    private readonly HashSet<string> program = (DependencyManifest.Read(testAssembly) ?? [])
        .Where(library => library.IsProject)
        .SelectMany(library => library.Assemblies)
        .Append(targetAssemblyName)
        .Append(Path.GetFileNameWithoutExtension(testAssembly))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>これまでに見つけた根の名前</summary>
    private readonly HashSet<string> known = new(StringComparer.Ordinal);

    /// <summary>根を調べ終えた assembly</summary>
    private readonly HashSet<Assembly> scanned = [];

    /// <summary>これまでに見つけた根</summary>
    private readonly List<StateRoot> roots = [];

    /// <summary>変異 assembly が参照をたどって使い得る assembly の単純名(変異 assembly を見つけるまで不在)</summary>
    private HashSet<string>? reachable;

    /// <summary>object の中身を状態として持つ側</summary>
    /// <remarks>
    /// 標準の型は file がテスト assembly の directory にあっても抱える側の状態としての扱い
    /// 配列も対象とテストの struct を並べたもの以外は抱える側の状態としての扱い
    /// 第三者の値型は抱える側が持つ値としての扱い
    /// </remarks>
    /// <param name="type">object の実際の型</param>
    /// <returns>型を定義した側(抱える側の状態とみなす型では不在)</returns>
    internal StateOwner? OwnerOf(Type type)
    {
        var defining =
            type.IsArray && type.GetElementType() is { IsValueType: true } element ? element : type;
        if (defining.IsArray || defining.Assembly.GetName().Name is not { } name)
        {
            return null;
        }

        if (program.Contains(name))
        {
            return StateOwner.Program;
        }

        return
            !defining.IsValueType
            && !name.StartsWith("System.", StringComparison.Ordinal)
            && Deployed(defining.Assembly)
            ? StateOwner.Library
            : null;
    }

    /// <summary>テスト assembly の directory から読み込んだ assembly か</summary>
    private bool Deployed(Assembly assembly) =>
        !assembly.IsDynamic
        && assembly.Location.Length > 0
        && Path.GetFullPath(assembly.Location).StartsWith(directory, StringComparison.Ordinal);

    /// <summary>
    /// 今読み込まれている assembly の根の全体
    /// 前に返した根の位置は変更なし
    /// </summary>
    /// <returns>見つけた順の根</returns>
    internal IReadOnlyList<StateRoot> Current()
    {
        if (scanned.Count == 0)
        {
            LoadProgram();
        }

        // 型の初期化子が別の assembly を読み込むことがあるので新しい assembly が無くなるまでの繰り返し
        while (
            AssemblyLoadContext.Default.Assemblies.Where(scanned.Add).ToArray()
                is { Length: > 0 } loaded
        )
        {
            reachable ??= loaded.FirstOrDefault(a =>
                !a.IsDynamic && a.GetName().Name == targetAssemblyName && a.Location.Length > 0
            )
                is { } target
                ? Closure(target.Location)
                : null;
            var found = loaded
                .SelectMany(assembly => Owned(assembly) is { } name ? Of(assembly, name) : [])
                .DistinctBy(root => root.Name)
                .Where(root => known.Add(root.Name))
                .ToArray();
            foreach (var type in found.Select(root => root.Field.DeclaringType!).Distinct())
            {
                Initialize(type);
            }

            roots.AddRange(found);
        }

        return roots;
    }

    /// <summary>
    /// 対象とテストの assembly の読み込み
    /// テストが後で初めて使う project の根を最初の基準に入れる処理
    /// </summary>
    private void LoadProgram()
    {
        foreach (var name in program)
        {
            try
            {
                AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name));
            }
            catch (Exception failure) when (failure is IOException or BadImageFormatException)
            {
                // 配備に無い assembly はテストも読み込めないもの
            }
        }
    }

    /// <summary>
    /// 型の初期化子の実行
    /// 失敗した型の field は値を読むときに失敗の型で表現
    /// </summary>
    private static void Initialize(Type type)
    {
        try
        {
            RuntimeHelpers.RunClassConstructor(type.TypeHandle);
        }
        catch (Exception failure)
            when (failure
                    is TypeInitializationException
                        or TypeLoadException
                        or IOException
                        or BadImageFormatException
            )
        {
            // 元の実行でもこの型を初めて使うテストが受けるのは同じ失敗
        }
    }

    /// <summary>
    /// assembly の側
    /// テスト assembly だけが使う第三者の assembly では不在
    /// </summary>
    /// <remarks>
    /// 変異 assembly の参照をまだ読めなければ第三者は全て変異 assembly が使い得るとみなす対象
    /// テスト assembly だけが使う assertion や mock の library の状態はテストの基盤の cache としての扱い
    /// </remarks>
    private StateOwner? Classify(string name)
    {
        if (program.Contains(name))
        {
            return StateOwner.Program;
        }

        return reachable is null || reachable.Contains(name) ? StateOwner.Library : null;
    }

    /// <summary>
    /// 変異 assembly から参照をたどって届く assembly の単純名
    /// 読むのはテスト assembly の directory にある file の metadata だけ
    /// </summary>
    private HashSet<string> Closure(string target)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([target]);
        while (pending.TryPop(out var path))
        {
            using var stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            var metadata = image.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                var candidate = Path.Combine(directory, name + ".dll");
                if (names.Add(name) && File.Exists(candidate))
                {
                    pending.Push(candidate);
                }
            }
        }

        return names;
    }

    /// <summary>根を採る assembly の単純名(採らない assembly では不在)</summary>
    /// <remarks>
    /// 対象とテストの assembly は名前が基盤の接頭辞で始まっても根を採る対象
    /// この worker 自身の assembly は対象が同じ名前の project を参照していても根を採らない対象
    /// 根を採らない理由は照合そのものによる状態の変化
    /// </remarks>
    private string? Owned(Assembly assembly)
    {
        if (
            assembly == typeof(StateRoots).Assembly
            || assembly.IsDynamic
            || string.IsNullOrEmpty(assembly.Location)
            || assembly.GetName().Name is not { } name
        )
        {
            return null;
        }

        if (program.Contains(name))
        {
            return name;
        }

        return
            Deployed(assembly)
            && !Infrastructure.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
            ? name
            : null;
    }

    /// <summary>一つの assembly の根</summary>
    private IEnumerable<StateRoot> Of(Assembly assembly, string name)
    {
        if (Classify(name) is not { } owner)
        {
            return [];
        }

        var own = StaticRootFields
            .Types(assembly)
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => StaticRootFields.Statics(type, name, owner));
        return owner == StateOwner.Program ? own.Concat(Instantiated(assembly)) : own;
    }

    /// <summary>metadata に現れる閉じた generic 型の根(定義が根を採る assembly のものだけ)</summary>
    private IEnumerable<StateRoot> Instantiated(Assembly assembly) =>
        StaticRootFields
            .ClosedTypes(assembly.ManifestModule)
            .SelectMany(type =>
                Owned(type.Assembly) is { } name && Classify(name) is { } owner
                    ? StaticRootFields.Statics(type, name, owner)
                    : []
            );
}
