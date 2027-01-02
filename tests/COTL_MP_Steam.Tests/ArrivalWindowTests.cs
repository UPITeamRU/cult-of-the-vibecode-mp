using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class ArrivalWindowTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryDistinctSlotMustArrive(int count)
    {
        var window = new ArrivalWindow();
        int mask = (1 << count) - 1;
        window.Begin(7, 100);
        for (int i = 0; i < count - 1; i++) window.Observe(7, i);
        window.Observe(7, 0);
        window.Observe(6, count - 1);
        window.Observe(8, count - 1);
        window.Observe(7, 32 + count - 1);
        window.Update(mask, 101);
        Assert.True(window.Waiting);
        window.Observe(7, count - 1);
        window.Update(mask, 101);
        Assert.False(window.Waiting);
    }

    [Fact]
    public void MissingPeerCannotExtendDeadlineOrReopenCompletedRoom()
    {
        var window = new ArrivalWindow();
        window.Begin(3, 10);
        window.Begin(3, 21);
        window.Update(7, 22);
        Assert.False(window.Waiting);
        window.Begin(3, 23);
        Assert.False(window.Waiting);
        window.Begin(4, 24);
        Assert.True(window.Waiting);
        Assert.Equal(0, window.Seen);
    }

    [Fact]
    public void DisconnectLeavesSparseSlotsAndMinimumGrace()
    {
        var window = new ArrivalWindow();
        window.Begin(4, 0);
        window.Observe(4, 0);
        window.Observe(4, 2);
        window.Update(0b101, 0.1f);
        Assert.True(window.Waiting);
        window.Update(0b111, 1);
        Assert.True(window.Waiting);
        window.Update(0b101, 1);
        Assert.False(window.Waiting);
    }
}
