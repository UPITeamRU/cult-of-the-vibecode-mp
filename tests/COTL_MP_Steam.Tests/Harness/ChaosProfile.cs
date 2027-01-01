namespace COTL_MP_Steam.Tests.Harness;

/// <summary>
/// Network impairment profile for deterministic Layer 1 chaos tests,
/// mirroring real internet conditions and Valve SteamNetworkingUtils NetworkDebug settings.
/// </summary>
public sealed record ChaosProfile
{
    public string Name { get; init; } = "Custom";
    /// <summary>Mean one-way propagation delay in milliseconds (RTT ~= 2 * OneWayDelayMs).</summary>
    public double OneWayDelayMs { get; init; }
    /// <summary>Uniform +/- jitter bound in milliseconds.</summary>
    public double JitterMs { get; init; }
    /// <summary>Percentage [0..100] of packets dropped per direction (reliable packets retransmit).</summary>
    public double LossPercent { get; init; }
    /// <summary>Percentage [0..100] of unreliable packets delayed extra to arrive out of order.</summary>
    public double ReorderPercent { get; init; }
    /// <summary>Extra delay in milliseconds applied to reordered packets (Valve default = 50ms).</summary>
    public double ReorderExtraDelayMs { get; init; } = 50.0;
    /// <summary>Percentage [0..100] of unreliable packets duplicated with a late copy.</summary>
    public double DuplicatePercent { get; init; }
    /// <summary>Max extra delay in milliseconds for duplicated packet copies (Valve default = 50ms).</summary>
    public double DuplicateMaxDelayMs { get; init; } = 50.0;
    /// <summary>Per-direction bandwidth cap in KB/s; 0 = unlimited.</summary>
    public int RateLimitKBPerSec { get; init; }
    /// <summary>Reliable retransmit timeout multiplier relative to nominal RTT.</summary>
    public double RetransmitRttFactor { get; init; } = 1.25;

    public static ChaosProfile CleanLan => new()
    {
        Name = nameof(CleanLan),
        OneWayDelayMs = 5.0,
        JitterMs = 2.0,
        LossPercent = 0.0,
        ReorderPercent = 0.0,
        DuplicatePercent = 0.0,
        RateLimitKBPerSec = 0,
    };

    public static ChaosProfile InternetTypical => new()
    {
        Name = nameof(InternetTypical),
        OneWayDelayMs = 45.0,
        JitterMs = 15.0,
        LossPercent = 2.0,
        ReorderPercent = 3.0,
        ReorderExtraDelayMs = 50.0,
        DuplicatePercent = 1.0,
        DuplicateMaxDelayMs = 50.0,
        RateLimitKBPerSec = 1024,
    };

    public static ChaosProfile InternetBad => new()
    {
        Name = nameof(InternetBad),
        OneWayDelayMs = 75.0,
        JitterMs = 35.0,
        LossPercent = 8.0,
        ReorderPercent = 10.0,
        ReorderExtraDelayMs = 75.0,
        DuplicatePercent = 5.0,
        DuplicateMaxDelayMs = 50.0,
        RateLimitKBPerSec = 256,
    };

    public static ChaosProfile ExtremeChaos => new()
    {
        Name = nameof(ExtremeChaos),
        OneWayDelayMs = 100.0,
        JitterMs = 50.0,
        LossPercent = 15.0,
        ReorderPercent = 20.0,
        ReorderExtraDelayMs = 120.0,
        DuplicatePercent = 10.0,
        DuplicateMaxDelayMs = 60.0,
        RateLimitKBPerSec = 128,
    };

    public static ChaosProfile MidTransitionStorm => new()
    {
        Name = nameof(MidTransitionStorm),
        OneWayDelayMs = 80.0,
        JitterMs = 40.0,
        LossPercent = 10.0,
        ReorderPercent = 25.0,
        ReorderExtraDelayMs = 150.0,
        DuplicatePercent = 10.0,
        DuplicateMaxDelayMs = 60.0,
        RateLimitKBPerSec = 256,
    };
}
