using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;
using Xunit.Sdk;

namespace COTL_MP_Steam.Tests;

/// <summary>
/// Mutation Twins Gate (docs/test-plan.md Section 3.4):
/// Verifies that every single one of the 9 SyncMutants flags causes its corresponding
/// regression test(s) to FAIL when enabled in isolation. If any mutant survives, this suite fails.
/// </summary>
[Collection(SyncMutantsCollection.Name)]
public sealed class MutationTwinTests
{
    public static IEnumerable<object[]> AllMutantTwins()
    {
        yield return new object[] { nameof(SyncMutants.DisableSnapshotSeqAndEpoch) };
        yield return new object[] { nameof(SyncMutants.UseRawUnclampedExtrapolation) };
        yield return new object[] { nameof(SyncMutants.DisableRoomTransitionEpoch) };
        yield return new object[] { nameof(SyncMutants.UsePreviousRoomGuestSpawn) };
        yield return new object[] { nameof(SyncMutants.DisableChurchDoorFallback) };
        yield return new object[] { nameof(SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans) };
        yield return new object[] { nameof(SyncMutants.DisableReviveGenerationGuard) };
        yield return new object[] { nameof(SyncMutants.DisableStructureIdPrimaryMatch) };
        yield return new object[] { nameof(SyncMutants.CapReceivePumpAt32) };
    }

    private static void AssertTargetFailsUnderMutant(Action enableMutant, params (string name, Action test)[] targets)
    {
        // Sanity check: every target MUST pass cleanly with mutants OFF
        using (new MutantScope())
        {
            foreach (var (_, test) in targets)
                test();
        }

        // Now enable ONLY the single mutant and prove EVERY target test catches it (throws XunitException)
        using (new MutantScope(enableMutant))
        {
            foreach (var (name, test) in targets)
            {
                bool failedAsExpected = false;
                try
                {
                    test();
                }
                catch (XunitException)
                {
                    failedAsExpected = true;
                }
                Assert.True(failedAsExpected, $"MUTANT SURVIVED! Target test '{name}' unexpectedly passed with mutant enabled.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllMutantTwins))]
    public void EveryMutantBreaksItsTargetTests(string mutantName)
    {
        switch (mutantName)
        {
            case nameof(SyncMutants.DisableSnapshotSeqAndEpoch):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.DisableSnapshotSeqAndEpoch = true,
                    (nameof(SnapshotSmootherTests.RejectsOutOfOrderSnapshots), SnapshotSmootherTests.AssertRejectsOutOfOrderSnapshots),
                    (nameof(SnapshotSmootherTests.DropsStaleRoomEpochSnapshots), SnapshotSmootherTests.AssertDropsStaleRoomEpochSnapshots));
                break;

            case nameof(SyncMutants.UseRawUnclampedExtrapolation):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.UseRawUnclampedExtrapolation = true,
                    (nameof(SnapshotSmootherTests.NoVelocitySpikeOnSameFrameBurst), SnapshotSmootherTests.AssertNoVelocitySpikeOnSameFrameBurst),
                    (nameof(SnapshotSmootherTests.AntiJitterDeadbandAndSmoothFollow), SnapshotSmootherTests.AssertAntiJitterDeadbandAndSmoothFollow));
                break;

            case nameof(SyncMutants.DisableRoomTransitionEpoch):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.DisableRoomTransitionEpoch = true,
                    (nameof(RoomTransitionTests.EliminatesRoomPingPong), RoomTransitionTests.AssertEliminatesRoomPingPong),
                    (nameof(RoomTransitionTests.GuestDoorRequestDebounceAndSafety), RoomTransitionTests.AssertGuestDoorRequestDebounceAndSafety));
                break;

            case nameof(SyncMutants.UsePreviousRoomGuestSpawn):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.UsePreviousRoomGuestSpawn = true,
                    (nameof(SpawnPointResolverTests.PropertySweep1000PrevPositions_AlwaysInBoundsAndIndependent),
                     SpawnPointResolverTests.AssertPropertySweep1000PrevPositionsAlwaysInBoundsAndIndependent));
                break;

            case nameof(SyncMutants.DisableChurchDoorFallback):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.DisableChurchDoorFallback = true,
                    (nameof(RoomTransitionTests.ChurchDoorFallbackResolution), RoomTransitionTests.AssertChurchDoorFallbackResolution));
                break;

            case nameof(SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.UseQuantizedHashEnemyIdAndHideOrphans = true,
                    (nameof(EnemyMatchRegistryTests.HostAssignedIdSurvivesSpawnDrift), EnemyMatchRegistryTests.AssertHostAssignedIdSurvivesSpawnDriftAndLiveMovement),
                    (nameof(EnemyMatchRegistryTests.BossNeverHiddenByOrphanTimer), EnemyMatchRegistryTests.AssertBossNeverHiddenByOrphanTimer));
                break;

            case nameof(SyncMutants.DisableReviveGenerationGuard):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.DisableReviveGenerationGuard = true,
                    (nameof(ReviveStateMachineTests.RevivedAppliedExactlyOncePerKnockout), ReviveStateMachineTests.AssertRevivedAppliedExactlyOncePerKnockout),
                    (nameof(ReviveStateMachineTests.RejectsAlivePlayerWakeSpam), ReviveStateMachineTests.AssertRejectsAlivePlayerWakeSpam),
                    (nameof(ReviveStateMachineTests.StaleZeroHpPacketAfterReviveDoesNotReKnockout), ReviveStateMachineTests.AssertStaleZeroHpPacketAfterReviveDoesNotReKnockout),
                    (nameof(ReviveStateMachineTests.HeartDeltaRebaselineNoFeedbackLoop), ReviveStateMachineTests.AssertHeartDeltaRebaselineNoFeedbackLoop));
                break;

            case nameof(SyncMutants.DisableStructureIdPrimaryMatch):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.DisableStructureIdPrimaryMatch = true,
                    (nameof(StructureMatchRegistryTests.MatchesStructureByIdThenSpatialTolerance), StructureMatchRegistryTests.AssertMatchesStructureByIdThenSpatialTolerance));
                break;

            case nameof(SyncMutants.CapReceivePumpAt32):
                AssertTargetFailsUnderMutant(
                    () => SyncMutants.CapReceivePumpAt32 = true,
                    (nameof(PacketCodecAndTransportTests.TransportPumpDrainsBurstOf128InSingleTick), PacketCodecAndTransportTests.AssertTransportPumpDrainsBurstOf128InSingleTick));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mutantName), mutantName, "Unknown mutant name.");
        }
    }
}
