using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Tests.Harness;
using Xunit;

namespace COTL_MP_Steam.Tests;

[Collection(SyncMutantsCollection.Name)]
public sealed class PacketCodecAndTransportTests
{
    internal static void AssertRoundTripAllPrimitivesAndUtf8Cyrillic()
    {
        var w = new CoreWriter();
        w.WriteByte(0xAB);
        w.WriteBool(true);
        w.WriteBool(false);
        w.WriteUShort(65535);
        w.WriteInt(-123456789);
        w.WriteUInt(0xDEADBEEFu);
        w.WriteLong(-9876543210123456L);
        w.WriteULong(0xCAFEBABE12345678UL);
        w.WriteFloat(-0f);
        w.WriteFloat(float.MaxValue);
        w.WriteDouble(Math.PI);
        w.WriteVec2(new NetVec2(-3.25f, 7.5f));
        w.WriteVec3(new NetVec3(3.00f, -6.15f, -0.29f));
        w.WriteString(string.Empty);
        w.WriteString("Ляхпуп");
        w.WriteString("Вова Бурцев");
        w.WriteString("Михоил Мирский");
        byte[] blob = { 0, 1, 2, 254, 255 };
        w.WriteBytes(blob, 0, blob.Length);
        w.WriteBytes(Array.Empty<byte>(), 0, 0);

        byte[] wire = w.ToArray();
        var r = new CoreReader(wire);

        Assert.Equal((byte)0xAB, r.ReadByte());
        Assert.True(r.ReadBool());
        Assert.False(r.ReadBool());
        Assert.Equal((ushort)65535, r.ReadUShort());
        Assert.Equal(-123456789, r.ReadInt());
        Assert.Equal(0xDEADBEEFu, r.ReadUInt());
        Assert.Equal(-9876543210123456L, r.ReadLong());
        Assert.Equal(0xCAFEBABE12345678UL, r.ReadULong());
        Assert.Equal(BitConverter.SingleToInt32Bits(-0f), BitConverter.SingleToInt32Bits(r.ReadFloat()));
        Assert.Equal(float.MaxValue, r.ReadFloat());
        Assert.Equal(Math.PI, r.ReadDouble());
        Assert.Equal(new NetVec2(-3.25f, 7.5f), r.ReadVec2());
        Assert.Equal(new NetVec3(3.00f, -6.15f, -0.29f), r.ReadVec3());
        Assert.Equal(string.Empty, r.ReadString());
        Assert.Equal("Ляхпуп", r.ReadString());
        Assert.Equal("Вова Бурцев", r.ReadString());
        Assert.Equal("Михоил Мирский", r.ReadString());
        Assert.Equal(blob, r.ReadBytes());
        Assert.Empty(r.ReadBytes());
        Assert.Equal(0, r.Remaining);
    }

    internal static void AssertMaxMessageCapAndTruncatedBufferSafety()
    {
        var w = new CoreWriter();
        byte[] tooBig = new byte[CoreWriter.MaxMessageBytes];
        // WriteBytes adds 4-byte length prefix -> exceeds 524,288 bytes cap
        Assert.Throws<InvalidOperationException>(() => w.WriteBytes(tooBig, 0, tooBig.Length));

        // Truncated string header
        var truncStr = new CoreWriter();
        truncStr.WriteUShort(10);
        truncStr.WriteByte(65);
        var r1 = new CoreReader(truncStr.ToArray());
        Assert.Throws<InvalidOperationException>(() => r1.ReadString());

        // Negative byte array length
        var negBytes = new CoreWriter();
        negBytes.WriteInt(-5);
        var r2 = new CoreReader(negBytes.ToArray());
        Assert.Throws<InvalidOperationException>(() => r2.ReadBytes());

        // Truncated primitive read
        var r3 = new CoreReader(new byte[] { 1, 2 });
        Assert.Throws<InvalidOperationException>(() => r3.ReadInt());
    }

    internal static void AssertTransportPumpDrainsBurstOf128InSingleTick()
    {
        var clock = new VirtualClock();
        var wire = new VirtualChaosWire(clock, ChaosProfile.CleanLan with { OneWayDelayMs = 5.0, JitterMs = 0.0 }, seed: 7);
        int received = 0;
        wire.Guest.OnMessage += (_, _) => received++;

        var burst = Enumerable.Range(1, 128).Select(i =>
        {
            var cw = new CoreWriter(16);
            cw.WriteByte(20);
            cw.WriteInt(i);
            return cw.ToArray();
        });

        wire.InjectBurst(fromHost: true, burst, reliable: false);
        clock.AdvanceMs(10.0);
        int drained = wire.Guest.Pump();

        Assert.Equal(128, drained);
        Assert.Equal(128, received);
        Assert.Equal(0, wire.Guest.ReadyQueueDepth);
    }

    [Fact]
    public void RoundTripAllPrimitivesAndUtf8Cyrillic()
    {
        using var _ = new MutantScope();
        AssertRoundTripAllPrimitivesAndUtf8Cyrillic();
    }

    [Fact]
    public void MaxMessageCapAndTruncatedBufferSafety()
    {
        using var _ = new MutantScope();
        AssertMaxMessageCapAndTruncatedBufferSafety();
    }

    [Fact]
    public void TransportPumpDrainsBurstOf128InSingleTick()
    {
        using var _ = new MutantScope();
        AssertTransportPumpDrainsBurstOf128InSingleTick();
    }
}
