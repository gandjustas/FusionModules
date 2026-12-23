using TUnit.Core.Interfaces;

namespace FusionModules.Tool.Tests;

/// <summary>
/// How many end-to-end tests run at once: each starts builds and probes of its own, several processes each. Each has
/// a fixture and a work directory of its own; the ones that build the repository's samples wait for each other
/// (<c>NotInParallel("samples")</c>). FUSION_MODULES_TEST_PARALLEL sets another number.
/// </summary>
public sealed class EndToEndLimit : IParallelLimit
{
    public int Limit { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("FUSION_MODULES_TEST_PARALLEL"), System.Globalization.CultureInfo.InvariantCulture, out var given) && given > 0
            ? given
            : Math.Clamp(Environment.ProcessorCount / 4, 2, 4);
}
