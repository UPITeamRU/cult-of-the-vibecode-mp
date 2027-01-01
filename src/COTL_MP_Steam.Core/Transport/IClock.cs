namespace COTL_MP_Steam.Core.Transport;

/// <summary>
/// Monotonic wall-clock abstraction for deterministic testing and runtime sync.
/// </summary>
public interface IClock
{
    double NowSeconds { get; }
}
