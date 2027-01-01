namespace Mutation.Domain;

/// <summary>基点から変わったファイルが対象の変異候補へ届く関係の判定と候補の範囲の選択</summary>
/// <remarks>
/// 関係は build graph が示す project の入力から導くもの
/// 既知の入力にない file も実行時に読まれる可能性を否定しない方針
/// file より細かい関係(変えたソースの未変更の呼び出し元・変えたテストが検出する production)は選べないので対象の全範囲へ広げる方針
/// 明示した変更行の部分集合だけは広げず未分析として残す方針
/// </remarks>
public static class ChangeImpact
{
    /// <summary>build の設定として対象とテストの build へ届く file の名前</summary>
    private static readonly HashSet<string> ConfigurationNames = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "global.json",
        "nuget.config",
        "packages.lock.json",
    };

    /// <summary>build の設定として対象とテストの build へ届く file の拡張子</summary>
    private static readonly HashSet<string> ConfigurationExtensions = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ".props",
        ".targets",
        ".ruleset",
        ".globalconfig",
        ".editorconfig",
        ".rsp",
    };

    /// <summary>変わったファイルの関係の判定と変異候補の範囲の選択</summary>
    /// <param name="changes">基点から変わったファイル(消えたファイルも対象)</param>
    /// <param name="graph">対象とテストとそれらが参照する project の入力</param>
    /// <param name="changedLinesOnly">変わった行に重なる変異だけを生成する明示した部分集合を求めるか</param>
    /// <returns>候補の範囲とその理由と未分析の関係</returns>
    public static ImpactAssessment Select(
        ChangedLines changes,
        TargetGraph graph,
        bool changedLinesOnly
    )
    {
        var classifier = new Classifier(graph);
        var reached = new List<(ImpactRelation Relation, string Path)>();
        foreach (var path in changes.Files.Order(StringComparer.Ordinal))
        {
            reached.Add((classifier.Classify(path, changes.Deleted.Contains(path)), path));
        }

        if (reached.Count == 0)
        {
            return new ImpactAssessment(
                new CandidateSelection(new SelectionScope.NoImpact(), [], []),
                new HashSet<string>(StringComparer.Ordinal)
            );
        }

        var production = reached
            .Where(entry => entry.Relation is ImpactRelation.ProductionChanged)
            .Select(entry => entry.Path)
            .ToArray();
        var reasons = Group(reached);
        return changedLinesOnly
            ? Subset(reasons, production)
            : new ImpactAssessment(
                new CandidateSelection(
                    new SelectionScope.FullProduction(),
                    WithCallers(reasons, production),
                    []
                ),
                null
            );
    }

    /// <summary>
    /// 明示した変更行の部分集合
    /// 候補は変えたソースだけに限定
    /// 届くその他の関係は未分析として残す方針
    /// </summary>
    private static ImpactAssessment Subset(ImpactReason[] reasons, string[] production)
    {
        var analysed = reasons
            .Where(reason => reason.Relation is ImpactRelation.ProductionChanged)
            .ToArray();
        var unanalysed = WithCallers(
            reasons
                .Where(reason => reason.Relation is not ImpactRelation.ProductionChanged)
                .ToArray(),
            production
        );
        return new ImpactAssessment(
            new CandidateSelection(new SelectionScope.ExplicitSubset(), analysed, unanalysed),
            production.ToHashSet(StringComparer.Ordinal)
        );
    }

    /// <summary>関係ごとの file の束ね</summary>
    private static ImpactReason[] Group(List<(ImpactRelation Relation, string Path)> reached) =>
        [
            .. reached
                .GroupBy(entry => entry.Relation)
                .Select(group => new ImpactReason(
                    group.Key,
                    [.. group.Select(entry => entry.Path)]
                )),
        ];

    /// <summary>変えたソースがある場合に行う未変更の呼び出し元の関係の追加</summary>
    private static ImpactReason[] WithCallers(ImpactReason[] reasons, string[] production) =>
        production.Length == 0
            ? [.. reasons]
            :
            [
                .. reasons,
                new ImpactReason(new ImpactRelation.CallersOfChangedProduction(), production),
            ];

    /// <summary>変わったファイルの関係を build graph の入力から判定する表引き</summary>
    private sealed class Classifier
    {
        /// <summary>対象のソース</summary>
        private readonly HashSet<string> productionSources;

        /// <summary>対にしたテストのソース</summary>
        private readonly HashSet<string> testSources;

        /// <summary>参照する project のソース</summary>
        private readonly HashSet<string> upstreamSources;

        /// <summary>ソース以外の build の入力と project file</summary>
        private readonly HashSet<string> buildInputs;

        /// <summary>対象とテストと参照する project の directory</summary>
        private readonly string[] projectDirectories;

        /// <summary>表引きの構築</summary>
        public Classifier(TargetGraph graph)
        {
            var projects = new[] { graph.Target, graph.Test }.Concat(graph.Upstream).ToArray();
            productionSources = graph.Target.Sources.ToHashSet(StringComparer.Ordinal);
            testSources = graph.Test.Sources.ToHashSet(StringComparer.Ordinal);
            upstreamSources = graph
                .Upstream.SelectMany(project => project.Sources)
                .ToHashSet(StringComparer.Ordinal);
            buildInputs = projects
                .SelectMany(project => project.OtherInputs.Append(project.ProjectFile))
                .ToHashSet(StringComparer.Ordinal);
            projectDirectories =
            [
                .. projects
                    .Select(project => project.ProjectDirectory)
                    .Where(directory => directory.Length > 0)
                    .Distinct(StringComparer.Ordinal),
            ];
        }

        /// <summary>変更の既知の関係の分類と入力との関係を否定できない変更の分類</summary>
        /// <param name="path">変わったファイルの絶対 path</param>
        /// <param name="deleted">基点にあって消えたファイルか</param>
        /// <returns>既知の入力との関係か入力との関係を否定できない理由</returns>
        public ImpactRelation Classify(string path, bool deleted)
        {
            if (productionSources.Contains(path))
            {
                return new ImpactRelation.ProductionChanged();
            }

            if (testSources.Contains(path))
            {
                return new ImpactRelation.TestChanged();
            }

            if (upstreamSources.Contains(path))
            {
                return new ImpactRelation.DependencyChanged();
            }

            if (buildInputs.Contains(path) || IsBuildConfiguration(path))
            {
                return new ImpactRelation.ConfigChanged();
            }

            return deleted ? new ImpactRelation.FileRemoved() : new ImpactRelation.UnknownInput();
        }

        /// <summary>対象かテストか参照する project の directory かその祖先に置かれた build の設定のファイルかどうかの判定</summary>
        private bool IsBuildConfiguration(string path)
        {
            var directory = Path.GetDirectoryName(path);
            var configuration =
                ConfigurationNames.Contains(Path.GetFileName(path))
                || ConfigurationExtensions.Contains(Path.GetExtension(path));
            return configuration
                && directory is not null
                && projectDirectories.Any(project =>
                    project == directory || IsUnder(project, directory)
                );
        }

        /// <summary>path が directory の下にあるか</summary>
        private static bool IsUnder(string path, string directory) =>
            path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
