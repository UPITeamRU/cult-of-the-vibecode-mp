using System;
using System.Text;
using COTL_MP_Steam.Core.Math;
using UnityEngine;

namespace COTL_MP_Steam.Net;

internal sealed class NetReader
{
	private readonly byte[] _buffer;

	private readonly int _end;

	private int _position;

	public int Remaining => _end - _position;

	// Transport receive buffers are reused as soon as Dispatch returns.
	internal NetReader CopyRemaining()
	{
		byte[] copy = new byte[Remaining];
		Buffer.BlockCopy(_buffer, _position, copy, 0, copy.Length);
		return new NetReader(copy, 0, copy.Length);
	}

	public NetReader(byte[] buffer, int offset, int length)
	{
		_buffer = buffer;
		_position = offset;
		_end = offset + length;
	}

	private void Need(int count)
	{
		if (count < 0 || count > _end - _position)
		{
			throw new InvalidOperationException("message truncated");
		}
	}

	public byte ReadByte()
	{
		Need(1);
		return _buffer[_position++];
	}

	public bool ReadBool()
	{
		return ReadByte() != 0;
	}

	public ushort ReadUShort()
	{
		Need(2);
		ushort result = (ushort)(_buffer[_position] | (_buffer[_position + 1] << 8));
		_position += 2;
		return result;
	}

	public int ReadInt()
	{
		return (int)ReadUInt();
	}

	public uint ReadUInt()
	{
		Need(4);
		int result = _buffer[_position] | (_buffer[_position + 1] << 8) | (_buffer[_position + 2] << 16) | (_buffer[_position + 3] << 24);
		_position += 4;
		return (uint)result;
	}

	public long ReadLong()
	{
		return (long)ReadULong();
	}

	public ulong ReadULong()
	{
		uint num = ReadUInt();
		uint num2 = ReadUInt();
		return num | ((ulong)num2 << 32);
	}

	public unsafe float ReadFloat()
	{
		uint num = ReadUInt();
		return *(float*)(&num);
	}

	public unsafe double ReadDouble()
	{
		ulong num = ReadULong();
		return *(double*)(&num);
	}

	public Vector2 ReadVector2()
	{
		return new Vector2(ReadFloat(), ReadFloat());
	}

	public Vector3 ReadVector3()
	{
		return new Vector3(ReadFloat(), ReadFloat(), ReadFloat());
	}

	public NetVec2 ReadNetVec2()
	{
		return new NetVec2(ReadFloat(), ReadFloat());
	}

	public NetVec3 ReadNetVec3()
	{
		return new NetVec3(ReadFloat(), ReadFloat(), ReadFloat());
	}

	public string ReadString()
	{
		ushort num = ReadUShort();
		if (num == 0)
		{
			return string.Empty;
		}
		Need(num);
		string result = Encoding.UTF8.GetString(_buffer, _position, num);
		_position += num;
		return result;
	}

	public byte[] ReadBytes()
	{
		int num = ReadInt();
		if (num < 0)
		{
			throw new InvalidOperationException("negative byte count");
		}
		Need(num);
		byte[] array = new byte[num];
		Buffer.BlockCopy(_buffer, _position, array, 0, num);
		_position += num;
		return array;
	}
}
