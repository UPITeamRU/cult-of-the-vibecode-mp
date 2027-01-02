using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using Xunit;

namespace COTL_MP_Steam.Tests;

public sealed class Protocol52Tests
{
    [Fact]
    public void LocalBuildColliderCannotMoveAConfirmedRemotePlayerOffThePier()
    {
        var floor = new RoomBounds2D(-8.277f, -2.49f, 5, 5);
        var actual = new NetVec3(-9.942f, -4.443f, 0);
        var smoother = new SnapshotSmoother();
        var bounds = SnapshotSmoother.PuppetBounds(floor, actual, false);
        Assert.True(smoother.Apply(new SnapshotSample(1, 2, 1, actual, NetVec2.Zero, 0, 0, 0, true), 1, bounds));
        Assert.Equal(actual, smoother.Step(1.01, 0.01f, bounds));
        Assert.Same(floor, SnapshotSmoother.PuppetBounds(floor, actual, true));
        Assert.Same(floor, SnapshotSmoother.PuppetBounds(floor, NetVec3.Zero, false));
    }

    [Fact]
    public void LatencyCompensationReducesRunningErrorAndSettlesOnLastSample()
    {
        var plain = new SnapshotSmoother(followSharpness: 34, maxLeadSeconds: .09f);
        var predicted = new SnapshotSmoother(followSharpness: 34, maxLeadSeconds: .09f);
        for (uint i = 1; i <= 60; i++)
        {
            var sample = new SnapshotSample(i, 3, i / 60d, new NetVec3(i / 10f, 0, 0), new NetVec2(6, 0), 0, 0, 0, true);
            double now = i / 60d + .06;
            plain.Apply(sample, now);
            predicted.Apply(sample, now);
            plain.Step(now, 1f / 60);
            predicted.Step(now, 1f / 60, transitSeconds: .06f);
        }
        Assert.True(predicted.CurrentPosition.X > plain.CurrentPosition.X + .25f);
        Assert.InRange(predicted.CurrentPosition.X, 6, 6.36f);
        for (int i = 1; i <= 60; i++)
            predicted.Step(1.06 + i / 60d, 1f / 60, transitSeconds: .06f);
        Assert.Equal(6f, predicted.CurrentPosition.X, 3);
    }

    [Theory]
    [InlineData(-1)] // WeatherStrength.Dusting
    [InlineData(0)]  // WeatherStrength.Light
    [InlineData(1)]  // WeatherStrength.Medium
    [InlineData(2)]  // WeatherStrength.Heavy
    [InlineData(3)]  // WeatherStrength.Extreme
    public void WeatherWirePreservesSignedDustingStrengthAndKeyEquality(int strength)
    {
        byte wire = WeatherWire.EncodeStrength(strength);
        sbyte decoded = WeatherWire.DecodeStrength(wire);
        Assert.Equal(strength, (int)decoded);

        const byte snowing = 3;
        int sentKey = WeatherWire.PackKey(snowing, decoded);
        int localKey = WeatherWire.PackKey(snowing, (sbyte)strength);
        Assert.Equal(localKey, sentKey);
        Assert.NotEqual(WeatherWire.PackKey(snowing, 0), WeatherWire.PackKey(snowing, -1));
    }
}
