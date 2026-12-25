using System.Globalization;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>build を記録し、検査器として決めた中身の assembly を書く代役</summary>
    private sealed class ProbingBuilds(Stage stage, (string Assembly, string? Symbols)[] emitted) : IReferenceBuilds
    {
        /// <summary>変わる assembly の全ては書けなかったことにする理由。書けたことにするなら不在</summary>
        public string? Incomplete { get; set; }

        /// <summary>build を求められた回数</summary>
        public int Built { get; private set; }

        public Task<ReferenceFailure?> RebuildAsync(TargetProjects projects, string evidenceDirectory, string control, TimeSpan timeout, CancellationToken cancellation)
        {
            Built++;
            return Task.FromResult<ReferenceFailure?>(new ReferenceFailure("build", "代役"));
        }

        public Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
            TargetProjects projects, string evidenceDirectory, string? control, TimeSpan timeout, CancellationToken cancellation)
        {
            Built++;
            return Task.FromResult<Result<ReferenceBuild, ReferenceFailure>>(Result.Failed(new ReferenceFailure("build", "代役")));
        }

        public Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
            ProbeSubject subject, IReadOnlyList<Mutant> mutants, string emitDirectory, Action probed, TimeSpan timeout, CancellationToken cancellation)
        {
            var branches = mutants.Select(mutant =>
            {
                probed();
                if (Incomplete is not null)
                {
                    return new ProbeOutcome.Accepted(Incomplete);
                }

                var (assembly, symbols) = emitted[mutant.Id.Value - 1];
                var directory = Directory.CreateDirectory(Path.Combine(emitDirectory, mutant.Id.Value.ToString(CultureInfo.InvariantCulture))).FullName;
                var outputs = new List<CompiledAssembly> { Write(directory, "Target", assembly, symbols, "Target.dll") };
                if (stage.Consumer is { } consumer)
                {
                    outputs.Add(Write(directory, "Consumer", consumer, null, "Consumer.dll", Path.Combine("plugins", "Consumer.dll")));
                }

                return (ProbeOutcome)new ProbeOutcome.Emitted(outputs);
            }).ToArray();
            return Task.FromResult<IReadOnlyList<ProbeOutcome>>(branches);
        }

        /// <summary>assembly 一つと、あれば pdb の書き出し</summary>
        private CompiledAssembly Write(string directory, string name, string assembly, string? symbols, params string[] deployed)
        {
            var path = Path.Combine(directory, name + ".dll");
            File.WriteAllText(path, assembly);
            var pdb = symbols is null ? null : Path.ChangeExtension(path, ".pdb");
            if (pdb is not null)
            {
                File.WriteAllText(pdb, symbols);
            }

            return new CompiledAssembly(path, pdb, [.. deployed.Select(relative => Path.Combine(stage.Deployed, relative))]);
        }
    }
}
