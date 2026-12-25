using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Mutation.Worker;

/// <summary>状態の根を持つ assembly の立場</summary>
internal enum RootOwner
{
    /// <summary>変異 assembly かテスト assembly</summary>
    Program,

    /// <summary>変異 assembly が参照をたどって使い得る第三者の assembly</summary>
    ProgramLibrary,

    /// <summary>テスト assembly だけが使う第三者の assembly。assertion や mock の library</summary>
    TestLibrary,
}

/// <summary>状態の指紋の根になる一つの static field</summary>
/// <param name="Name">assembly と型と field の名前による根の名前</param>
/// <param name="Field">読む static field</param>
/// <param name="Owner">field を持つ assembly の立場</param>
internal sealed record StateRoot(string Name, FieldInfo Field, RootOwner Owner);

/// <summary>process の状態の指紋の根になる static field の集まり</summary>
/// <remarks>
/// テスト assembly の directory から読み込んだ assembly と変異 assembly の、全ての型の static field を根にする
/// generic 型の static は型引数の組ごとに別なので、変異 assembly とテスト assembly の metadata に現れる閉じた型を根にする
/// generic の文脈の中や反映だけで閉じる型と、thread ごとの static field は根にできない。その状態を通した汚染は順をたどる側の対照が見つける
/// テスト実行の基盤の assembly と、遅延で埋まるだけの compiler の cache は根にしない
/// 新たに読み込まれた assembly の根は次の採取から加わり、照合では変化として現れる
/// </remarks>
/// <param name="testAssembly">テスト assembly の絶対 path</param>
/// <param name="targetAssemblyName">変異 assembly の単純名</param>
internal sealed class StateRoots(string testAssembly, string targetAssemblyName)
{
    /// <summary>テスト実行の基盤として根から外す assembly の名前の接頭辞</summary>
    private static readonly string[] Infrastructure =
    [
        "xunit", "Microsoft.TestPlatform", "Microsoft.VisualStudio.TestPlatform", "Microsoft.CodeCoverage",
        "Microsoft.VisualStudio.CodeCoverage", "Microsoft.Testing.", "testhost", "Mutation.Worker", "NuGet.",
    ];

    /// <summary>テスト assembly を置いた directory</summary>
    private readonly string directory = Path.GetDirectoryName(Path.GetFullPath(testAssembly)) + Path.DirectorySeparatorChar;

    /// <summary>テスト assembly の単純名</summary>
    private readonly string testName = Path.GetFileNameWithoutExtension(testAssembly);

    /// <summary>根を調べ終えた assembly</summary>
    private readonly HashSet<Assembly> scanned = [];

    /// <summary>これまでに見つけた根</summary>
    private readonly List<StateRoot> roots = [];

    /// <summary>根の名前から、その根を持つ assembly の立場への対応</summary>
    private readonly Dictionary<string, RootOwner> owners = new(StringComparer.Ordinal);

    /// <summary>変異 assembly が参照をたどって使い得る assembly の単純名。変異 assembly を見つけるまで不在</summary>
    private HashSet<string>? reachable;

    /// <summary>根の立場。知らない根は対象とみなす</summary>
    /// <param name="root">根の名前</param>
    /// <returns>根を持つ assembly の立場</returns>
    internal RootOwner OwnerOf(string root) => owners.GetValueOrDefault(root, RootOwner.Program);

    /// <summary>今読み込まれている assembly の根の全体</summary>
    /// <returns>見つけた順の根</returns>
    internal IReadOnlyList<StateRoot> Current()
    {
        var loaded = AssemblyLoadContext.Default.Assemblies.ToArray();
        reachable ??= loaded.FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == targetAssemblyName && a.Location.Length > 0) is { } target
            ? Closure(target.Location)
            : null;
        foreach (var assembly in loaded)
        {
            if (scanned.Add(assembly) && Owned(assembly) is { } name)
            {
                roots.AddRange(Of(assembly, name).Where(root => owners.TryAdd(root.Name, root.Owner)));
            }
        }

        return roots;
    }

    /// <summary>変異 assembly かテスト assembly の名前か</summary>
    private bool IsProgram(string name) => name == targetAssemblyName || name == testName;

    /// <summary>assembly の立場。変異 assembly の参照をまだ読めなければ第三者を全て変異 assembly が使い得るとみなす</summary>
    private RootOwner Classify(string name)
    {
        if (IsProgram(name))
        {
            return RootOwner.Program;
        }

        return reachable is null || reachable.Contains(name) ? RootOwner.ProgramLibrary : RootOwner.TestLibrary;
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
    /// <remarks>変異 assembly とテスト assembly は、名前が基盤の接頭辞で始まっても根を採る</remarks>
    private string? Owned(Assembly assembly)
    {
        if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location) || assembly.GetName().Name is not { } name)
        {
            return null;
        }

        if (IsProgram(name))
        {
            return name;
        }

        return Path.GetFullPath(assembly.Location).StartsWith(directory, StringComparison.Ordinal)
            && !Infrastructure.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
            ? name
            : null;
    }

    /// <summary>一つの assembly の根。テスト assembly だけが使う第三者の assembly は、状態をテストの基盤の cache とみなして根にしない</summary>
    private IEnumerable<StateRoot> Of(Assembly assembly, string name)
    {
        var owner = Classify(name);
        if (owner == RootOwner.TestLibrary)
        {
            return [];
        }

        var own = Types(assembly).Where(type => !type.ContainsGenericParameters).SelectMany(type => Statics(type, name, owner));
        return owner == RootOwner.Program ? own.Concat(Instantiated(assembly)) : own;
    }

    /// <summary>metadata に現れる閉じた generic 型の根。定義が根を採る assembly のものに限る</summary>
    private IEnumerable<StateRoot> Instantiated(Assembly assembly) =>
        ClosedTypes(assembly.ManifestModule).SelectMany(type =>
            Owned(type.Assembly) is { } name && Classify(name) is var owner and not RootOwner.TestLibrary ? Statics(type, name, owner) : []);

    /// <summary>一つの閉じた型の根</summary>
    [SuppressMessage("Major Vulnerability", "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の static field を読むことが指紋の目的で、値は hash にするだけで書き換えない")]
    private static IEnumerable<StateRoot> Statics(Type type, string name, RootOwner owner)
    {
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return CompilerCache(type)
            ? []
            : type.GetFields(statics).Where(Stateful).Select(field => new StateRoot($"{name}:{type.FullName}.{field.Name}", field, owner));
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
            if (Resolve(module, MetadataTokens.GetToken(MetadataTokens.TypeSpecificationHandle(row))) is { IsConstructedGenericType: true, ContainsGenericParameters: false } type)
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
        catch (Exception failure) when (failure is BadImageFormatException or ArgumentException or TypeLoadException or IOException)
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

    /// <summary>意味を持たず遅延で埋まるだけの compiler の cache と、変異の切替そのものの型か</summary>
    private static bool CompilerCache(Type type) =>
        type.FullName == "MutationInjected.MutantSwitch"
        || type.Name == "<>O"
        || type.Name.Contains(">O__", StringComparison.Ordinal)
        || type.Name.StartsWith("<>o__", StringComparison.Ordinal)
        || type.Name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal);

    /// <summary>状態を持ち得る static field か。定数、thread ごとの field、lambda の cache は外す</summary>
    private static bool Stateful(FieldInfo field) =>
        !field.IsLiteral && !field.IsDefined(typeof(ThreadStaticAttribute)) && !field.Name.StartsWith("<>9", StringComparison.Ordinal);
}
