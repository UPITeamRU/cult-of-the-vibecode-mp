using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class MirroredEffectPoolTests
{
    [Fact]
    public void ScopedMirroringNeverPoisonsUnrelatedEffectsOutsideScope()
    {
        var pool = new MirroredEffectPool();

        // Outside mirror scope: real enemy projectile or local player spell is never marked.
        Assert.False(pool.IsMirroringScopeActive);
        Assert.False(pool.ShouldMarkOnAppear(isRemoteOwned: false));

        // Inside mirror scope: synchronous mirrored curse spawn is marked.
        pool.EnterMirrorScope();
        Assert.True(pool.IsMirroringScopeActive);
        Assert.True(pool.ShouldMarkOnAppear(isRemoteOwned: false));

        // Nested scope unwinds cleanly without prematurely closing the outer scope.
        pool.EnterMirrorScope();
        pool.ExitMirrorScope();
        Assert.True(pool.IsMirroringScopeActive);

        pool.ExitMirrorScope();
        Assert.False(pool.IsMirroringScopeActive);

        // Immediately after MirrorCast returns (no 0.5s global window!):
        // real enemy projectile or local spell is NOT poisoned, while delayed remote-owned swarm IS still caught.
        Assert.False(pool.ShouldMarkOnAppear(isRemoteOwned: false));
        Assert.True(pool.ShouldMarkOnAppear(isRemoteOwned: true));
    }

    [Fact]
    public void PooledProjectileFlagsCapturedOnceAndRestoredAcrossHostReuseCycles()
    {
        var pool = new MirroredEffectPool();
        const int pooledKey = 4201;

        var original = new ProjectilePoolSnapshot(
            isProjectilesParent: false,
            explosive: true,
            canParry: true,
            canKnockBack: true,
            homeInOnTarget: true,
            temporaryHomeInOnTarget: false,
            angleNoiseAmplitude: 12.5f);

        var mutated = new ProjectilePoolSnapshot(
            isProjectilesParent: true,
            explosive: false,
            canParry: false,
            canKnockBack: false,
            homeInOnTarget: false,
            temporaryHomeInOnTarget: false,
            angleNoiseAmplitude: 0f);

        for (int cycle = 0; cycle < 100; cycle++)
        {
            // Activation 1: mirrored guest curse borrows this pooled slot on Host.
            Assert.True(pool.Mark(pooledKey));
            Assert.True(pool.SaveOriginalFlagsIfNeeded(pooledKey, original));

            // Subsequent appear hooks (Start / SetOwner) must NOT overwrite saved original flags with mutated values.
            Assert.False(pool.SaveOriginalFlagsIfNeeded(pooledKey, mutated));
            Assert.True(pool.IsMarked(pooledKey));

            // Disable/recycle releases mirror mark and returns exact original flags for restoration.
            Assert.True(pool.TryRelease(pooledKey, out ProjectilePoolSnapshot restored, out bool hadSaved));
            Assert.True(hadSaved);
            Assert.False(pool.IsMarked(pooledKey));
            Assert.Equal(original.IsProjectilesParent, restored.IsProjectilesParent);
            Assert.Equal(original.Explosive, restored.Explosive);
            Assert.Equal(original.CanParry, restored.CanParry);
            Assert.Equal(original.CanKnockBack, restored.CanKnockBack);
            Assert.Equal(original.HomeInOnTarget, restored.HomeInOnTarget);
            Assert.Equal(original.TemporaryHomeInOnTarget, restored.TemporaryHomeInOnTarget);
            Assert.Equal(original.AngleNoiseAmplitude, restored.AngleNoiseAmplitude);

            // Second release (e.g. both OnDisable and Lease.OnDisable firing) is a clean no-op.
            Assert.False(pool.TryRelease(pooledKey, out _, out bool hadSavedAgain));
            Assert.False(hadSavedAgain);
        }

        Assert.Equal(0, pool.MarkedCount);
        Assert.Equal(0, pool.SavedFlagsCount);
    }

    [Fact]
    public void ResetClearsScopeMarksAndSavedFlags()
    {
        var pool = new MirroredEffectPool();
        pool.EnterMirrorScope();
        pool.Mark(10);
        pool.SaveOriginalFlagsIfNeeded(10, new ProjectilePoolSnapshot(false, false, true, true, false, false, 0f));

        pool.Reset();

        Assert.False(pool.IsMirroringScopeActive);
        Assert.False(pool.IsMarked(10));
        Assert.Equal(0, pool.MarkedCount);
        Assert.Equal(0, pool.SavedFlagsCount);
    }
}
