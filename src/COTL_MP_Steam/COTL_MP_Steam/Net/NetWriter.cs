using System;
using System.Text;
using COTL_MP_Steam.Core.Math;
using UnityEngine;

namespace COTL_MP_Steam.Net;

internal sealed class NetWriter
{
	private byte[] _buffer;

	private int _position;

	public byte[] Buffer => _buffer;

	public int Length => _position;

	public NetWriter(int capacity = 256)
	{
		_buffer = new byte[capacity];
	}

	public void Reset()
	{
		_position = 0;
	}

	private void Ensure(int count)
	{
		if (_position + count > _buffer.Length)
		{
			Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _position + count));
		}
	}

	public void WriteByte(byte value)
	{
		Ensure(1);
		_buffer[_position++] = value;
	}

	public void WriteBool(bool value)
	{
		WriteByte(value ? ((byte)1) : ((byte)0));
	}

	public void WriteUShort(ushort value)
	{
		Ensure(2);
		_buffer[_position++] = (byte)value;
		_buffer[_position++] = (byte)(value >> 8);
	}

	public void WriteInt(int value)
	{
		WriteUInt((uint)value);
	}

	public void WriteUInt(uint value)
	{
		Ensure(4);
		_buffer[_position++] = (byte)value;
		_buffer[_position++] = (byte)(value >> 8);
		_buffer[_position++] = (byte)(value >> 16);
		_buffer[_position++] = (byte)(value >> 24);
	}

	public void WriteLong(long value)
	{
		WriteULong((ulong)value);
	}

	public void WriteULong(ulong value)
	{
		WriteUInt((uint)value);
		WriteUInt((uint)(value >> 32));
	}

	public unsafe void WriteFloat(float value)
	{
		WriteUInt(*(uint*)(&value));
	}

	public unsafe void WriteDouble(double value)
	{
		WriteULong(*(ulong*)(&value));
	}

	public void WriteVector2(Vector2 value)
	{
		WriteFloat(value.x);
		WriteFloat(value.y);
	}

	public void WriteVector3(Vector3 value)
	{
		WriteFloat(value.x);
		WriteFloat(value.y);
		WriteFloat(value.z);
	}

	public void WriteNetVec2(NetVec2 value)
	{
		WriteFloat(value.X);
		WriteFloat(value.Y);
	}

	public void WriteNetVec3(NetVec3 value)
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
		if (bytes.Length > 65535)
		{
			throw new ArgumentException("string too long for the wire");
		}
		WriteUShort((ushort)bytes.Length);
		Ensure(bytes.Length);
		System.Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
		_position += bytes.Length;
	}

	public void WriteBytes(byte[] data, int offset, int count)
	{
		WriteInt(count);
		Ensure(count);
		System.Buffer.BlockCopy(data, offset, _buffer, _position, count);
		_position += count;
	}
}
