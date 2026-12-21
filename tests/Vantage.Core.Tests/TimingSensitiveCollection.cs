using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Tests that measure wall-clock time, and the WPF tests whose first window start-up is heavy
/// enough to delay them, run here: alone, after every other test, so neither skews the other on a
/// small CI machine.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingSensitiveCollection
{
    public const string Name = "Timing-sensitive";
}
