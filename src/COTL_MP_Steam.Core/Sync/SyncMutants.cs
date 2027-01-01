namespace COTL_MP_Steam.Core.Sync;

/// <summary>
/// Test-only mutation twin toggles (docs/test-plan.md Section 3.4).
/// All flags default to false in production. Enabling any flag re-introduces the corresponding
/// legacy v0.1.0 bug so mutation tests prove each regression test can fail.
/// </summary>
public static class SyncMutants
{
    public static bool DisableSnapshotSeqAndEpoch;
    public static bool UseRawUnclampedExtrapolation;
    public static bool DisableRoomTransitionEpoch;
    public static bool UsePreviousRoomGuestSpawn;
    public static bool DisableChurchDoorFallback;
    public static bool UseQuantizedHashEnemyIdAndHideOrphans;
    public static bool DisableReviveGenerationGuard;
    public static bool DisableStructureIdPrimaryMatch;
    public static bool CapReceivePumpAt32;

    public static bool AnyActive =>
        DisableSnapshotSeqAndEpoch ||
        UseRawUnclampedExtrapolation ||
        DisableRoomTransitionEpoch ||
        UsePreviousRoomGuestSpawn ||
        DisableChurchDoorFallback ||
        UseQuantizedHashEnemyIdAndHideOrphans ||
        DisableReviveGenerationGuard ||
        DisableStructureIdPrimaryMatch ||
        CapReceivePumpAt32;

    public static void ResetAll()
    {
        DisableSnapshotSeqAndEpoch = false;
        UseRawUnclampedExtrapolation = false;
        DisableRoomTransitionEpoch = false;
        UsePreviousRoomGuestSpawn = false;
        DisableChurchDoorFallback = false;
        UseQuantizedHashEnemyIdAndHideOrphans = false;
        DisableReviveGenerationGuard = false;
        DisableStructureIdPrimaryMatch = false;
        CapReceivePumpAt32 = false;
    }
}
