using Mutation.Domain;

namespace Mutation.Application;

/// <summary>
/// 一回の走行に並べた対象の指定の検査
/// 置き場と報告で対象と suite の組を指す名前と報告の相対 path の基準の決定
/// </summary>
internal static class RunTargets
{
    /// <summary>名前の中で対象 project とテスト project と target framework を区切る文字</summary>
    private const char Qualifier = '@';

    /// <summary>一回の走行として成り立たない指定の組み合わせの検出</summary>
    /// <remarks>
    /// target framework の名前は置き場の path と build の property に入るので受けるのは TFM に使う文字だけ
    /// build は全対象で一回なので渡せる構成は一つだけ
    /// 同じ組が重複した場合は同じ置き場と報告への二度の書き込み
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <returns>成り立たなければその理由(成り立てば不在)</returns>
    public static PipelineFailure.TargetsConflict? Conflict(IReadOnlyList<TargetProjects> targets)
    {
        var illegal = targets.FirstOrDefault(target =>
            target.TargetFramework is { } framework && !FrameworkNames.IsValid(framework)
        );
        if (illegal is not null)
        {
            return new PipelineFailure.TargetsConflict(
                "target framework の名前に使えない文字がある。英数字で始まり、英数字と `.`、`-`、`_` だけからなる名前を指定する"
            );
        }

        var configurations = targets
            .Select(target => target.Configuration)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (configurations.Length > 1)
        {
            return new PipelineFailure.TargetsConflict(
                $"build 構成が混在している({string.Join(", ", configurations)})。build は全対象で一回で、構成を一つしか渡せない"
            );
        }

        var duplicate = targets
            .GroupBy(target =>
                (
                    target.ProjectPath,
                    target.TestProjectPath,
                    Framework: target.TargetFramework?.ToUpperInvariant()
                )
            )
            .FirstOrDefault(group => group.Skip(1).Any());
        return duplicate is null
            ? null
            : new PipelineFailure.TargetsConflict(
                $"同じ対象とテストと target framework の組が重複している({duplicate.Key.ProjectPath}, {duplicate.Key.TestProjectPath}, {duplicate.First().TargetFramework ?? "未指定"})"
            );
    }

    /// <summary>置き場と報告で対象を指す名前を指定と同じ順に並べた列</summary>
    /// <remarks>
    /// 名前は対象 project の file 名
    /// 同じ file 名の対象が複数あればその中で異なるテスト project の file 名と target framework を `@` で添えて区別
    /// それでも重なる名前だけに並べた順に連番を付加
    /// 対象 project の file 名が他と重ならなければ名前はその file 名のまま
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <returns>対象ごとに一意の名前</returns>
    public static string[] Names(IReadOnlyList<TargetProjects> targets) => Plan(targets).Names;

    /// <summary>同じ対象 project と構成と target framework の指定を別々のテスト project で検査する対象の組</summary>
    /// <remarks>
    /// 組の名前は対象の名前からテスト project の file 名を除いた名前
    /// 対象の名前や他の組と重なる場合は連番の付加
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <returns>二件以上の対象を持つ組の列(組に入る対象は指定の順)</returns>
    public static SuiteGroup[] Groups(IReadOnlyList<TargetProjects> targets) =>
        Plan(targets).Groups;

    /// <summary>対象の名前と組の決定</summary>
    private static (string[] Names, SuiteGroup[] Groups) Plan(IReadOnlyList<TargetProjects> targets)
    {
        var proposed = new string[targets.Count];
        var groupNames = new Dictionary<int, string>();
        var stems = Enumerable
            .Range(0, targets.Count)
            .GroupBy(index => Stem(targets[index].ProjectPath), StringComparer.Ordinal);
        foreach (var stem in stems)
        {
            var members = stem.Select(index => targets[index]).ToArray();
            var byTest = members
                .Select(target => Stem(target.TestProjectPath))
                .Distinct(StringComparer.Ordinal)
                .Skip(1)
                .Any();
            var byFramework = members
                .Select(target => target.TargetFramework)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Skip(1)
                .Any();
            foreach (var index in stem)
            {
                proposed[index] = Qualified(stem.Key, targets[index], byTest, byFramework);
                groupNames[index] = Qualified(stem.Key, targets[index], false, byFramework);
            }
        }

        var suites = Enumerable
            .Range(0, targets.Count)
            .GroupBy(index => SuiteKey(targets[index]))
            .Where(group => group.Skip(1).Any())
            .Select(group => group.ToArray())
            .ToArray();
        var names = Unique([.. proposed, .. suites.Select(group => groupNames[group[0]])]);
        var groups = suites
            .Select((group, offset) => new SuiteGroup(names[targets.Count + offset], group))
            .ToArray();
        return (names[..targets.Count], groups);
    }

    /// <summary>同じ変異の集合を別々のテスト suite で検査する対象を見分ける鍵</summary>
    private static (string Project, string Configuration, string? Framework) SuiteKey(
        TargetProjects target
    ) => (target.ProjectPath, target.Configuration, target.TargetFramework?.ToUpperInvariant());

    /// <summary>対象 project の file 名に区別に要るテスト project の file 名と target framework を添えた名前</summary>
    private static string Qualified(
        string stem,
        TargetProjects target,
        bool byTest,
        bool byFramework
    )
    {
        var name = stem;
        if (byTest)
        {
            name += Qualifier + Stem(target.TestProjectPath);
        }

        if (
            byFramework
            && target.TargetFramework is { } framework
            && FrameworkNames.IsValid(framework)
        )
        {
            name += Qualifier + framework;
        }

        return name;
    }

    /// <summary>重なる名前に並べた順に連番を付ける処理</summary>
    private static string[] Unique(string[] proposed)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var names = new string[proposed.Length];
        for (var index = 0; index < proposed.Length; index++)
        {
            var name = proposed[index];
            var suffix = 1;
            while (!used.Add(name))
            {
                suffix++;
                name = $"{proposed[index]}-{suffix}";
            }

            names[index] = name;
        }

        return names;
    }

    /// <summary>project file の拡張子を除いた file 名</summary>
    private static string Stem(string projectPath) => Path.GetFileNameWithoutExtension(projectPath);

    /// <summary>全対象 project を含み報告内の相対 path の基準になる directory</summary>
    public static string ReportRoot(IReadOnlyList<TargetProjects> targets)
    {
        var common = Segments(targets[0]);
        foreach (var target in targets.Skip(1))
        {
            var other = Segments(target);
            var shared = 0;
            while (
                shared < common.Length && shared < other.Length && common[shared] == other[shared]
            )
            {
                shared++;
            }

            common = common[..shared];
        }

        var root = string.Join(Path.DirectorySeparatorChar, common);
        return root.Length == 0 ? Path.DirectorySeparatorChar.ToString() : root;
    }

    /// <summary>対象 project が居る directory を区切りで割った要素列</summary>
    private static string[] Segments(TargetProjects target) =>
        Path.GetDirectoryName(target.ProjectPath)!.Split(Path.DirectorySeparatorChar);
}
