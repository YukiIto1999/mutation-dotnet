using System.Globalization;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>build を記録し検査器として決めた中身の assembly を書く代役</summary>
    private sealed class ProbingBuilds(Stage stage, (string Assembly, string? Symbols)[] emitted)
        : IReferenceBuilds
    {
        /// <summary>変わる assembly を全ては書けなかったことにする理由(書けたことにするなら不在)</summary>
        public string? Incomplete { get; set; }

        /// <summary>"reject" の変異を検査器が拒む診断</summary>
        public const string Rejection = "CS0019";

        /// <summary>"accepted" の変異で変わる assembly を全ては書けなかった理由</summary>
        public const string Unwritten = "csc の後の task が対象の中間 assembly を受け取る";

        /// <summary>build を求められた回数</summary>
        public int Built { get; private set; }

        /// <summary>受け入れた変異の assembly を書くために検査器に渡された directory(検査器にかけていなければ不在)</summary>
        public string? EmitDirectory { get; private set; }

        public Task<ReferenceFailure?> RebuildAsync(
            TargetProjects projects,
            string evidenceDirectory,
            string control,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            Built++;
            return Task.FromResult<ReferenceFailure?>(new ReferenceFailure("build", "代役"));
        }

        public Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
            TargetProjects projects,
            string evidenceDirectory,
            string? control,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            Built++;
            return Task.FromResult<Result<ReferenceBuild, ReferenceFailure>>(
                Result.Failed(new ReferenceFailure("build", "代役"))
            );
        }

        public Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
            ProbeSubject subject,
            IReadOnlyList<Mutant> mutants,
            string emitDirectory,
            Action<Mutant, ProbeOutcome> probed,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            EmitDirectory = emitDirectory;
            var branches = new List<ProbeOutcome>();
            foreach (var mutant in mutants)
            {
                var branch = Probe(mutant, emitDirectory);
                probed(mutant, branch);
                branches.Add(branch);
            }

            return Task.FromResult<IReadOnlyList<ProbeOutcome>>(branches);
        }

        /// <summary>決めた中身に従って検査器が返す変異一件分の結果</summary>
        private ProbeOutcome Probe(Mutant mutant, string emitDirectory)
        {
            var (assembly, symbols) = emitted[mutant.Id.Value - 1];
            if (Incomplete is not null || assembly == "accepted")
            {
                return new ProbeOutcome.Accepted(Incomplete ?? Unwritten);
            }
            if (assembly == "reject")
            {
                return new ProbeOutcome.Rejected(Rejection);
            }

            var directory = Directory
                .CreateDirectory(
                    Path.Combine(
                        emitDirectory,
                        mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
                    )
                )
                .FullName;
            var outputs = new List<CompiledAssembly>
            {
                Write(directory, "Target", assembly, symbols, "Target.dll"),
            };
            if (stage.Consumer is { } consumer)
            {
                outputs.Add(
                    Write(
                        directory,
                        "Consumer",
                        consumer,
                        null,
                        "Consumer.dll",
                        Path.Combine("plugins", "Consumer.dll")
                    )
                );
            }

            return new ProbeOutcome.Emitted(outputs);
        }

        /// <summary>assembly 一つと存在する場合の pdb の書き出し</summary>
        private CompiledAssembly Write(
            string directory,
            string name,
            string assembly,
            string? symbols,
            params string[] deployed
        )
        {
            var path = Path.Combine(directory, name + ".dll");
            File.WriteAllText(path, assembly);
            var pdb = symbols is null ? null : Path.ChangeExtension(path, ".pdb");
            if (pdb is not null)
            {
                File.WriteAllText(pdb, symbols);
            }

            return new CompiledAssembly(
                path,
                pdb,
                [.. deployed.Select(relative => Path.Combine(stage.Deployed, relative))]
            );
        }
    }
}
