using System;
using System.Text;
using COTL_MP_Steam.Core.Math;

namespace COTL_MP_Steam.Core.Sync;

/// <summary>
/// Pure C# binary writer matching COTL_MP_Steam's little-endian wire format.
/// </summary>
public sealed class CoreWriter
{
    public const int MaxMessageBytes = 524288;

    private byte[] _buffer;
    private int _position;

    public byte[] Buffer => _buffer;
    public int Length => _position;

    public CoreWriter(int capacity = 256)
    {
        _buffer = new byte[capacity < 16 ? 16 : capacity];
    }

    public void Reset() => _position = 0;

    public byte[] ToArray()
    {
        var copy = new byte[_position];
        System.Buffer.BlockCopy(_buffer, 0, copy, 0, _position);
        return copy;
    }

    private void Ensure(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (_position + count > MaxMessageBytes)
            throw new InvalidOperationException($"message exceeds max size {MaxMessageBytes}");
        if (_position + count > _buffer.Length)
        {
            int next = System.Math.Min(MaxMessageBytes, System.Math.Max(_buffer.Length * 2, _position + count));
            Array.Resize(ref _buffer, next);
        }
    }

    public void WriteByte(byte value)
    {
        Ensure(1);
        _buffer[_position++] = value;
    }

    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteUShort(ushort value)
    {
        Ensure(2);
        _buffer[_position++] = (byte)value;
        _buffer[_position++] = (byte)(value >> 8);
    }

    public void WriteInt(int value) => WriteUInt((uint)value);

    public void WriteUInt(uint value)
    {
        Ensure(4);
        _buffer[_position++] = (byte)value;
        _buffer[_position++] = (byte)(value >> 8);
        _buffer[_position++] = (byte)(value >> 16);
        _buffer[_position++] = (byte)(value >> 24);
    }

    public void WriteLong(long value) => WriteULong((ulong)value);

    public void WriteULong(ulong value)
    {
        WriteUInt((uint)value);
        WriteUInt((uint)(value >> 32));
    }

    public unsafe void WriteFloat(float value) => WriteUInt(*(uint*)&value);

    public unsafe void WriteDouble(double value) => WriteULong(*(ulong*)&value);

    public void WriteVec2(NetVec2 value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
    }

    public void WriteVec3(NetVec3 value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
        WriteFloat(value.Z);
    }

    public void WriteString(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteUShort(0);
            return;
        }
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > ushort.MaxValue)
            throw new ArgumentException("string too long for the wire", nameof(value));
        WriteUShort((ushort)bytes.Length);
        Ensure(bytes.Length);
        System.Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
    }

    public void WriteBytes(byte[] data, int offset, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        WriteInt(count);
        if (count == 0)
            return;
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        Ensure(count);
        System.Buffer.BlockCopy(data, offset, _buffer, _position, count);
        _position += count;
    }
}

/// <summary>
/// Pure C# binary reader matching CoreWriter / NetWriter wire format with strict bounds checking.
/// </summary>
public sealed class CoreReader
{
    private readonly byte[] _buffer;
    private readonly int _end;
    private int _position;

    public int Remaining => _end - _position;

    public CoreReader(byte[] buffer, int offset, int length)
    {
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || length < 0 || offset + length > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(length));
        _buffer = buffer;
        _position = offset;
        _end = offset + length;
    }

    public CoreReader(byte[] buffer) : this(buffer, 0, buffer?.Length ?? 0) { }

    private void Need(int count)
    {
        if (count < 0 || count > _end - _position)
            throw new InvalidOperationException("message truncated");
    }

    public byte ReadByte()
    {
        Need(1);
        return _buffer[_position++];
    }

    public bool ReadBool() => ReadByte() != 0;

    public ushort ReadUShort()
    {
        Need(2);
        ushort result = (ushort)(_buffer[_position] | (_buffer[_position + 1] << 8));
        _position += 2;
        return result;
    }

    public int ReadInt() => (int)ReadUInt();

    public uint ReadUInt()
    {
        Need(4);
        int result = _buffer[_position]
            | (_buffer[_position + 1] << 8)
            | (_buffer[_position + 2] << 16)
            | (_buffer[_position + 3] << 24);
        _position += 4;
        return (uint)result;
    }

    public long ReadLong() => (long)ReadULong();

    public ulong ReadULong()
    {
        uint lo = ReadUInt();
        uint hi = ReadUInt();
        return lo | ((ulong)hi << 32);
    }

    public unsafe float ReadFloat()
    {
        uint bits = ReadUInt();
        return *(float*)&bits;
    }

    public unsafe double ReadDouble()
    {
        ulong bits = ReadULong();
        return *(double*)&bits;
    }

    public NetVec2 ReadVec2() => new NetVec2(ReadFloat(), ReadFloat());

    public NetVec3 ReadVec3() => new NetVec3(ReadFloat(), ReadFloat(), ReadFloat());

    public string ReadString()
    {
        ushort len = ReadUShort();
        if (len == 0) return string.Empty;
        Need(len);
        string result = Encoding.UTF8.GetString(_buffer, _position, len);
        _position += len;
        return result;
    }

    public byte[] ReadBytes()
    {
        int len = ReadInt();
        if (len < 0)
            throw new InvalidOperationException("negative byte count");
        Need(len);
        var arr = new byte[len];
        if (len > 0)
        {
            System.Buffer.BlockCopy(_buffer, _position, arr, 0, len);
            _position += len;
        }
        return arr;
    }
}
