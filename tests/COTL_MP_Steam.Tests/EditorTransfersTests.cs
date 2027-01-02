using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class EditorTransfersTests
{
    private readonly EditorTransfers<object> _transfers = new();
    private readonly object _a = new();
    private readonly object _b = new();

    [Fact]
    public void SameIdFromTwoPeersKeepsChannelsAndPayloadsSeparate()
    {
        Assert.True(_transfers.Begin(_a, 1, 3, 3, 0));
        Assert.True(_transfers.Append(_a, 1, 0, [10, 11], 1));
        Assert.True(_transfers.Begin(_b, 1, 4, 1, 1));
        Assert.False(_transfers.Begin(_a, 1, 5, 1, 1));
        Assert.True(_transfers.Append(_b, 1, 0, [20], 2));
        Assert.True(_transfers.Finish(_b, 1, 3, out var channel, out var data));
        Assert.Equal(4, channel);
        Assert.Equal(new byte[] { 20 }, data);
        Assert.False(_transfers.Finish(_b, 1, 4, out _, out _));
        Assert.True(_transfers.Append(_a, 1, 2, [12], 4));
        Assert.True(_transfers.Finish(_a, 1, 5, out channel, out data));
        Assert.Equal(3, channel);
        Assert.Equal(new byte[] { 10, 11, 12 }, data);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(int.MaxValue, 2)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    public void BadChunkDropsOnlyItsOwnTransfer(int offset, int length)
    {
        Assert.True(_transfers.Begin(_a, 1, 1, 2, 0));
        Assert.True(_transfers.Begin(_b, 1, 2, 1, 0));
        Assert.True(_transfers.Append(_a, 1, 0, [1], 0));
        Assert.False(_transfers.Append(_a, 1, offset, new byte[length], 1));
        Assert.False(_transfers.Append(_a, 1, 1, [2], 2));
        Assert.False(_transfers.Finish(_a, 1, 2, out _, out _));
        Assert.True(_transfers.Append(_b, 1, 0, [3], 2));
        Assert.True(_transfers.Finish(_b, 1, 2, out _, out _));
    }

    [Fact]
    public void IdleTimeoutReleasesCapacityButProgressRenewsIt()
    {
        const float timeout = EditorTransfers<object>.IdleSeconds;
        Assert.False(_transfers.Begin(_a, 1, 1, int.MaxValue, 0));
        Assert.False(_transfers.Begin(_a, 1, 1, 0, 0));
        for (int i = 0; i < EditorTransfers<object>.MaxOpen; i++)
            Assert.True(_transfers.Begin(_a, i, 1, 2, 0));
        Assert.False(_transfers.Begin(_b, 0, 1, 1, 1));
        Assert.True(_transfers.Append(_a, 0, 0, [1], timeout - 1));
        _transfers.Expire(timeout);
        Assert.True(_transfers.Begin(_b, 0, 1, 1, timeout));
        Assert.False(_transfers.Append(_a, 1, 0, [1], timeout));
        Assert.True(_transfers.Append(_a, 0, 1, [2], timeout));
        Assert.False(_transfers.Finish(_a, 0, 2 * timeout, out _, out _));
    }

    [Fact]
    public void DisconnectIncompleteEndAndResetFreeSlots()
    {
        Assert.True(_transfers.Begin(_a, 1, 1, 1, 0));
        Assert.True(_transfers.Begin(_b, 1, 1, 1, 0));
        _transfers.Disconnect(_a);
        Assert.False(_transfers.Append(_a, 1, 0, [1], 1));
        Assert.False(_transfers.Begin(_b, 1, 1, 1, 1));
        Assert.False(_transfers.Finish(_b, 1, 1, out _, out _));
        Assert.True(_transfers.Begin(_b, 1, 1, 1, 1));
        _transfers.Clear();
        Assert.False(_transfers.Append(_b, 1, 0, [1], 2));
    }
}
