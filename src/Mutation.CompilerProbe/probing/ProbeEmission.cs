using System.Collections.Immutable;

namespace Mutation.CompilerProbe;

/// <summary>一つの compilation の出力の byte 列</summary>
/// <param name="Assembly">実行時の assembly</param>
/// <param name="Reference">参照 assembly</param>
/// <param name="Symbols">
/// pdb
/// 元の build が pdb を別の file に書かなければ不在
/// </param>
internal sealed record ProbeImages(
    ImmutableArray<byte> Assembly,
    ImmutableArray<byte> Reference,
    ImmutableArray<byte>? Symbols
);

/// <summary>入力を変えた compilation の出力と元の出力との違い</summary>
/// <param name="images">出力の byte 列</param>
/// <param name="original">元の出力の byte 列</param>
/// <param name="surfaceChanged">method の本体を除いた形が private な宣言まで含めて元と違うかの計算(要るときに一度だけ呼び出し)</param>
internal sealed class ProbeEmission(
    ProbeImages images,
    ProbeImages original,
    Func<bool> surfaceChanged
)
{
    /// <summary>method の本体を除いた形の違い</summary>
    private readonly Lazy<bool> surface = new(surfaceChanged);

    /// <summary>実行時の assembly が元と byte 単位で違うか</summary>
    internal bool AssemblyChanged { get; } =
        !images.Assembly.AsSpan().SequenceEqual(original.Assembly.AsSpan());

    /// <summary>参照 assembly が元と byte 単位で違うか</summary>
    internal bool ReferenceChanged { get; } =
        !images.Reference.AsSpan().SequenceEqual(original.Reference.AsSpan());

    /// <summary>この出力を参照する csc の出力が変わり得るか</summary>
    /// <remarks>
    /// 参照の method の本体は csc の読み取り対象外
    /// 参照 assembly を読む csc に届くのは参照 assembly の違いだけ
    /// 実行時の assembly を読む csc では generator と analyzer が private な宣言も見るので届くのは本体を除いた形の違い
    /// </remarks>
    /// <param name="form">参照する出力の形</param>
    /// <returns>変わり得れば真</returns>
    internal bool Reaches(OutputForm form) =>
        ReferenceChanged || (form != OutputForm.Reference && AssemblyChanged && surface.Value);

    /// <summary>参照に渡す出力の byte 列</summary>
    /// <param name="form">参照する出力の形</param>
    /// <returns>実行時の assembly か参照 assembly</returns>
    internal ImmutableArray<byte> Image(OutputForm form) =>
        form == OutputForm.Reference ? images.Reference : images.Assembly;

    /// <summary>実行時の assembly と pdb の書き出し</summary>
    /// <param name="compile">出力の名前を決める csc の記録</param>
    /// <param name="directory">書く directory</param>
    /// <returns>
    /// 書いた file の絶対 path
    /// 元の build が pdb を別の file に書かなければ pdb は不在
    /// </returns>
    internal (string Assembly, string? Symbols) Save(ProbeCompile compile, string directory)
    {
        Directory.CreateDirectory(directory);
        var assembly = Path.Combine(directory, compile.Parsed.OutputFileName!);
        Write(assembly, images.Assembly);
        if (images.Symbols is not { } content)
        {
            return (assembly, null);
        }

        var symbols = Path.Combine(
            directory,
            Path.GetFileName(compile.Parsed.PdbPath ?? Path.ChangeExtension(assembly, ".pdb"))
        );
        Write(symbols, content);
        return (assembly, symbols);
    }

    /// <summary>byte 列一つの file への書き出し</summary>
    private static void Write(string path, ImmutableArray<byte> content)
    {
        using var file = File.Create(path);
        file.Write(content.AsSpan());
    }
}
