using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class PentagramReturnTests
{
    [Fact]
    public void ForcedCloseReturnsExactlyOnceEvenAfterLongMapUse()
    {
        var portal = new PentagramReturn();
        Assert.False(portal.TryReturn(3, 1, false, false, false));
        portal.Open(3);
        Assert.False(portal.TryReturn(3, 90, mapOpen: true, travelling: false, blocked: false));
        Assert.True(portal.TryReturn(3, 91, false, false, false));
        Assert.False(portal.TryReturn(3, 92, false, false, false));
    }

    [Fact]
    public void RefusedTravelWaitsForReplyThenForConversationToEnd()
    {
        var portal = new PentagramReturn();
        portal.Open(3);
        portal.RequestTravel(5);
        Assert.False(portal.TryReturn(3, 16.99, false, false, false));
        Assert.False(portal.TryReturn(3, 17, false, false, true));
        Assert.True(portal.TryReturn(3, 20, false, false, false));
    }

    [Theory]
    [InlineData(4u, false)]
    [InlineData(3u, true)]
    public void AcceptedTravelDiscardsPendingReturn(uint epoch, bool travelling)
    {
        var portal = new PentagramReturn();
        portal.Open(3);
        portal.RequestTravel(5);
        Assert.False(portal.TryReturn(epoch, 6, false, travelling, false));
        Assert.False(portal.TryReturn(3, 19, false, false, false));
        Assert.False(portal.Active);
    }

    [Fact]
    public void CancelOrDisconnectClearsOldRequestIncludingItsDeadline()
    {
        var portal = new PentagramReturn();
        portal.Open(3);
        portal.RequestTravel(5);
        portal.Clear();
        Assert.False(portal.TryReturn(3, 6, false, false, false));
        portal.Open(3);
        Assert.True(portal.TryReturn(3, 7, false, false, false));
    }
}
