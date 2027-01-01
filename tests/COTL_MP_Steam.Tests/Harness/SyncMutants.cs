using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests.Harness;

/// <summary>
/// Serializes all tests in the SyncMutants collection so static mutant flags never race
/// with parallel tests. Every test class referencing Core sync logic joins this collection.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SyncMutantsCollection
{
    public const string Name = "SyncMutants";
}

/// <summary>
/// RAII helper guaranteeing SyncMutants.ResetAll() even if an assertion throws.
/// </summary>
public sealed class MutantScope : IDisposable
{
    public MutantScope(Action? enableMutant = null)
    {
        SyncMutants.ResetAll();
        enableMutant?.Invoke();
    }

    public void Dispose()
    {
        SyncMutants.ResetAll();
    }
}
