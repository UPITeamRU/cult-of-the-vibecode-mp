using COTL_MP_Steam.Core.Transport;

namespace COTL_MP_Steam.Tests.Harness;

public interface ITestClock : IClock
{
    long NowMs { get; }
}

public sealed class VirtualClock : ITestClock
{
    public double NowSeconds { get; private set; }
    public long NowMs => (long)Math.Round(NowSeconds * 1000.0);

    public void Advance(double deltaSeconds)
    {
        if (deltaSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "VirtualClock cannot move backwards.");
        NowSeconds += deltaSeconds;
    }

    public void AdvanceMs(double deltaMs) => Advance(deltaMs / 1000.0);

    public void Reset(double startSeconds = 0.0) => NowSeconds = startSeconds;
}
