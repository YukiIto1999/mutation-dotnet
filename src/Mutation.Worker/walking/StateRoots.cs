using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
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
/// テスト assembly の directory から読み込んだ assembly と変異 assembly の、全ての型の static field を根にする
/// generic 型の static は型引数の組ごとに別なので、変異 assembly とテスト assembly の metadata に現れる閉じた型を根にする
/// generic の文脈の中や反映だけで閉じる型と、thread ごとの static field は根にできない。その状態を通した汚染は順をたどる側の対照が見つける
/// テスト実行の基盤の assembly、テスト assembly だけが使う第三者の library、遅延で埋まるだけの compiler の cache は根にしない。変異したプログラムは、参照しない library の static field を直接は書き換えられない
/// 対象とテストの assembly は最初の採取で全て読み込む。根を持つ型の初期化子は、見つけた時点で値を読む前に走らせる
/// 後から読み込まれた assembly の根は次の採取から加わり、照合では変化として現れる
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

    /// <summary>変異 assembly、テスト assembly、テストの deps.json が project として載せる assembly の単純名</summary>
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

    /// <summary>変異 assembly が参照をたどって使い得る assembly の単純名。変異 assembly を見つけるまで不在</summary>
    private HashSet<string>? reachable;

    /// <summary>object の中身を状態として持つ側</summary>
    /// <remarks>
    /// 標準の型は、file がテスト assembly の directory にあっても抱える側の状態とみなす。配列も、対象とテストの struct を並べたもの以外は同じ
    /// 第三者の値型は、抱える側が持つ値とみなす
    /// </remarks>
    /// <param name="type">object の実際の型</param>
    /// <returns>型を定義した側。抱える側の状態とみなす型では不在</returns>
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

    /// <summary>今読み込まれている assembly の根の全体。前に返した根の位置は変わらない</summary>
    /// <returns>見つけた順の根</returns>
    internal IReadOnlyList<StateRoot> Current()
    {
        if (scanned.Count == 0)
        {
            LoadProgram();
        }

        // 型の初期化子が別の assembly を読み込むことがあるので、新しい assembly が無くなるまで繰り返す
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

    /// <summary>対象とテストの assembly の読み込み。テストが後で初めて使う project の根を、最初の基準に入れる</summary>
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
                // 配備に無い assembly は、テストも読み込めない
            }
        }
    }

    /// <summary>型の初期化子の実行。失敗した型の field は、値を読むときに失敗の型で表す</summary>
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
            // 元の実行でも、この型を初めて使うテストが同じ失敗を受ける
        }
    }

    /// <summary>assembly の側。テスト assembly だけが使う第三者の assembly では不在</summary>
    /// <remarks>変異 assembly の参照をまだ読めなければ、第三者を全て変異 assembly が使い得るとみなす。テスト assembly だけが使う assertion や mock の library の状態は、テストの基盤の cache とみなす</remarks>
    private StateOwner? Classify(string name)
    {
        if (program.Contains(name))
        {
            return StateOwner.Program;
        }

        return reachable is null || reachable.Contains(name) ? StateOwner.Library : null;
    }

    /// <summary>変異 assembly から参照をたどって届く assembly の単純名。テスト assembly の directory にある file の metadata だけを読む</summary>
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

    /// <summary>根を採る assembly の単純名。採らない assembly では不在</summary>
    /// <remarks>
    /// 対象とテストの assembly は、名前が基盤の接頭辞で始まっても根を採る。
    /// この worker 自身の assembly は、対象が同じ名前の project を参照していても根を採らない。照合そのものが状態を変えるからである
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

        var own = Types(assembly)
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => Statics(type, name, owner));
        return owner == StateOwner.Program ? own.Concat(Instantiated(assembly)) : own;
    }

    /// <summary>metadata に現れる閉じた generic 型の根。定義が根を採る assembly のものに限る</summary>
    private IEnumerable<StateRoot> Instantiated(Assembly assembly) =>
        ClosedTypes(assembly.ManifestModule)
            .SelectMany(type =>
                Owned(type.Assembly) is { } name && Classify(name) is { } owner
                    ? Statics(type, name, owner)
                    : []
            );

    /// <summary>一つの閉じた型の根</summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の static field を読むことが指紋の目的で、値は hash にするだけで書き換えない"
    )]
    private static IEnumerable<StateRoot> Statics(Type type, string name, StateOwner owner)
    {
        const BindingFlags statics =
            BindingFlags.Static
            | BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.DeclaredOnly;
        return CompilerCache(type)
            ? []
            : type.GetFields(statics)
                .Where(Stateful)
                .Select(field => new StateRoot(
                    $"{name}:{type.FullName}.{field.Name}",
                    field,
                    owner
                ));
    }

    /// <summary>module の metadata が型の指定として持つ、閉じた generic 型</summary>
    /// <remarks>型引数が generic の文脈の変数である指定は、文脈が無いので解決できない。読み込めない assembly の型を含む指定も飛ばす</remarks>
    private static IEnumerable<Type> ClosedTypes(Module module)
    {
        int count;
        using (var stream = File.OpenRead(module.FullyQualifiedName))
        using (var image = new PEReader(stream))
        {
            count = image.GetMetadataReader().GetTableRowCount(TableIndex.TypeSpec);
        }

        for (var row = 1; row <= count; row++)
        {
            if (
                Resolve(
                    module,
                    MetadataTokens.GetToken(MetadataTokens.TypeSpecificationHandle(row))
                ) is
                { IsConstructedGenericType: true, ContainsGenericParameters: false } type
            )
            {
                yield return type;
            }
        }
    }

    /// <summary>型の指定の解決。閉じていないか読み込めなければ不在</summary>
    private static Type? Resolve(Module module, int token)
    {
        try
        {
            return module.ResolveType(token);
        }
        catch (Exception failure)
            when (failure
                    is BadImageFormatException
                        or ArgumentException
                        or TypeLoadException
                        or IOException
            )
        {
            return null;
        }
    }

    /// <summary>読める型の全体。読めない型は飛ばす</summary>
    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException failure)
        {
            return failure.Types.OfType<Type>();
        }
    }

    /// <summary>意味を持たず遅延で埋まるだけの compiler の cache、変異の切替そのもの、TUnit がテスト assembly に生成したテストの登録の型か</summary>
    private static bool CompilerCache(Type type) =>
        type.FullName == "MutationInjected.MutantSwitch"
        || type.Namespace?.StartsWith("TUnit.Generated", StringComparison.Ordinal) == true
        || type.Name == "<>O"
        || type.Name.Contains(">O__", StringComparison.Ordinal)
        || type.Name.StartsWith("<>o__", StringComparison.Ordinal)
        || type.Name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal);

    /// <summary>状態を持ち得る static field か。定数、thread ごとの field、lambda の cache、値を読めない pointer は外す</summary>
    private static bool Stateful(FieldInfo field) =>
        !field.IsLiteral
        && GraphReaders.TypeOf(field) is { IsPointer: false, IsFunctionPointer: false }
        && !field.IsDefined(typeof(ThreadStaticAttribute))
        && !field.Name.StartsWith("<>9", StringComparison.Ordinal);
}
