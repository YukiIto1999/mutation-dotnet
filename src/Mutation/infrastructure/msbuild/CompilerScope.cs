using Microsoft.CodeAnalysis.CSharp;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml;
using System.Xml.Linq;

namespace Mutation.Infrastructure.Msbuild;

public static partial class CompilerCaptures
{
    /// <summary>compiler の実体の内容 hash での記述</summary>
    /// <param name="compilerPath">binlog の csc 呼出しの実行 file の絶対 path</param>
    /// <returns>実行 file と その directory の全 file の記述 読めなければ不在</returns>
    public static CompilerIdentity? Identify(string compilerPath)
    {
        if (!Path.IsPathRooted(compilerPath) || Path.GetDirectoryName(compilerPath) is not { } directory || !Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            var files = Directory.EnumerateFiles(directory).Append(compilerPath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            return InputClosure.Describe(files) is { } described
                ? new CompilerIdentity(compilerPath, InputClosure.Sha256Of(described))
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>静的に閉じた project だけを記録の候補にするための判定</summary>
    private static bool IsClosed(CompileEvaluation evaluation, CSharpCommandLineArguments arguments, string baseDirectory)
    {
        if (evaluation.BuildEvents || string.IsNullOrEmpty(evaluation.SdkRoot) || !Path.IsPathRooted(evaluation.SdkRoot))
        {
            return false;
        }

        var sdkRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(evaluation.SdkRoot)) + Path.DirectorySeparatorChar;
        bool Outside(string path) => !Path.GetFullPath(path, baseDirectory).StartsWith(sdkRoot, StringComparison.Ordinal);
        return evaluation.BuildFiles.Where(Outside).All(IsDeclarativeBuildFile)
            && arguments
                .AnalyzerReferences.Select(reference => Path.GetFullPath(reference.FilePath, baseDirectory))
                .Where(Outside)
                .All(path => DeclaresGenerator(path) == false);
    }

    /// <summary>SDK 外の build file に未知の task または target 内での計算が無いことの確認</summary>
    private static bool IsDeclarativeBuildFile(string path)
    {
        try
        {
            var project = XDocument.Load(path);
            return !project.Descendants().Any(element => element.Name.LocalName == "UsingTask")
                && project.Descendants().Where(element => element.Name.LocalName == "Target").All(IsDeclarativeTarget);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return false;
        }
    }

    /// <summary>SDK 外の target では現在の SDK 入力集合に現れるソースの登録だけを許可</summary>
    private static bool IsDeclarativeTarget(XElement target) =>
        target.Attributes().All(attribute =>
            attribute.Name.LocalName is "Name" or "Condition" or "BeforeTargets" or "AfterTargets"
            && !IsDynamic(attribute.Value))
        && target.Elements().All(IsDeclarativeTargetStep)
        && !target.Descendants().Any(element =>
            IsDynamic(element.Value) || element.Attributes().Any(attribute => IsDynamic(attribute.Value)));

    /// <summary>ファイル I/O のない target 内の手順の判定</summary>
    private static bool IsDeclarativeTargetStep(XElement step) =>
        step.Name.LocalName switch
        {
            "Message" or "Warning" or "Error" => !step.HasElements,
            "ItemGroup" => step.Elements().All(IsSourceRegistration),
            _ => false,
        };

    /// <summary>C# compile 入力または Microsoft.NET.Test.Sdk のソース選択用の補助 item の宣言に限った判定</summary>
    private static bool IsSourceRegistration(XElement item) =>
        item.Name.LocalName is "Compile" or "CompileAfter" or "ProgramCompiles" or "RemoveExistingMicrosoftNETTestSdkProgram"
        && !item.HasElements
        && item.Attributes().All(attribute => attribute.Name.LocalName is "Include" or "Remove" or "Condition");

    /// <summary>実行時の property function と glob と file 存否への依存の検出</summary>
    private static bool IsDynamic(string expression) =>
        expression.Contains("$([", StringComparison.Ordinal)
        || expression.Contains("Exists", StringComparison.OrdinalIgnoreCase)
        || expression.AsSpan().IndexOfAny('*', '?') >= 0;

    /// <summary>assembly が Roslyn の generator の属性を持つ型を含むか 読めなければ不在</summary>
    private static bool? DeclaresGenerator(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            if (!image.HasMetadata)
            {
                return null;
            }

            var reader = image.GetMetadataReader();
            return reader.CustomAttributes.Any(handle => IsGeneratorAttribute(reader, reader.GetCustomAttribute(handle)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>属性の型が Microsoft.CodeAnalysis.GeneratorAttribute か</summary>
    private static bool IsGeneratorAttribute(MetadataReader reader, CustomAttribute attribute)
    {
        var (name, ns) = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => TypeNameOf(reader, reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
            HandleKind.MethodDefinition => TypeNameOf(
                reader,
                reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()
            ),
            _ => (null, null),
        };
        return name == "GeneratorAttribute" && ns == "Microsoft.CodeAnalysis";
    }

    /// <summary>型の参照か定義の名前と namespace</summary>
    private static (string? Name, string? Namespace) TypeNameOf(MetadataReader reader, EntityHandle handle) =>
        handle.Kind switch
        {
            HandleKind.TypeReference => (
                reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name),
                reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Namespace)
            ),
            HandleKind.TypeDefinition => (
                reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
                reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Namespace)
            ),
            _ => (null, null),
        };

}
