using System;
using System.Collections.Generic;
using System.Text;

namespace Hbs.Core.Binary
{
    /// <summary>
    /// Big-endian Supercell-style writer. Mirrors the semantics of the server's
    /// UCS.Helpers.List.Writer extension methods exactly (BE ints, Int24, SC
    /// strings as i32 length + UTF-8 with -1 for null, VInt with the +0x40/0x80/0xC0
    /// continuation tags).
    /// </summary>
    public sealed class ByteWriter
    {
        private readonly List<byte> _buffer;

        public ByteWriter()
        {
            _buffer = new List<byte>(256);
        }

        public ByteWriter(int capacity)
        {
            _buffer = new List<byte>(capacity);
        }

        public int Count
        {
            get { return _buffer.Count; }
        }

        public void AddByte(int value)
        {
            _buffer.Add((byte)value);
        }

        public void AddBool(bool value)
        {
            _buffer.Add(value ? (byte)1 : (byte)0);
        }

        public void AddUShort(ushort value)
        {
            _buffer.Add((byte)(value >> 8));
            _buffer.Add((byte)value);
        }

        public void AddInt(int value)
        {
            _buffer.Add((byte)(value >> 24));
            _buffer.Add((byte)(value >> 16));
            _buffer.Add((byte)(value >> 8));
            _buffer.Add((byte)value);
        }

        public void AddUInt24(int value)
        {
            _buffer.Add((byte)(value >> 16));
            _buffer.Add((byte)(value >> 8));
            _buffer.Add((byte)value);
        }

        public void AddLong(long value)
        {
            unchecked
            {
                _buffer.Add((byte)(value >> 56));
                _buffer.Add((byte)(value >> 48));
                _buffer.Add((byte)(value >> 40));
                _buffer.Add((byte)(value >> 32));
                _buffer.Add((byte)(value >> 24));
                _buffer.Add((byte)(value >> 16));
                _buffer.Add((byte)(value >> 8));
                _buffer.Add((byte)value);
            }
        }

        public void AddVInt(int value)
        {
            if (value >= 0)
            {
                if (value >= 64)
                {
                    if (value >= 8192)
                    {
                        if (value >= 1048576)
                        {
                            if (value >= 134217728)
                            {
                                _buffer.Add((byte)((value & 0x3F) | 0x80));
                                _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                                _buffer.Add((byte)(((value >> 13) & 0x7F) | 0x80));
                                _buffer.Add((byte)(((value >> 20) & 0x7F) | 0x80));
                                _buffer.Add((byte)((value >> 27) & 0xF));
                            }
                            else
                            {
                                _buffer.Add((byte)((value & 0x3F) | 0x80));
                                _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                                _buffer.Add((byte)(((value >> 13) & 0x7F) | 0x80));
                                _buffer.Add((byte)((value >> 20) & 0x7F));
                            }
                        }
                        else
                        {
                            _buffer.Add((byte)((value & 0x3F) | 0x80));
                            _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                            _buffer.Add((byte)((value >> 13) & 0x7F));
                        }
                    }
                    else
                    {
                        _buffer.Add((byte)((value & 0x3F) | 0x80));
                        _buffer.Add((byte)((value >> 6) & 0x7F));
                    }
                }
                else
                {
                    _buffer.Add((byte)(value & 0x3F));
                }
            }
            else if (value <= -64)
            {
                if (value <= -8192)
                {
                    if (value <= -1048576)
                    {
                        if (value <= -134217728)
                        {
                            _buffer.Add((byte)((value & 0x3F) | 0xC0));
                            _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                            _buffer.Add((byte)(((value >> 13) & 0x7F) | 0x80));
                            _buffer.Add((byte)(((value >> 20) & 0x7F) | 0x80));
                            _buffer.Add((byte)((value >> 27) & 0xF));
                        }
                        else
                        {
                            _buffer.Add((byte)((value & 0x3F) | 0xC0));
                            _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                            _buffer.Add((byte)(((value >> 13) & 0x7F) | 0x80));
                            _buffer.Add((byte)((value >> 20) & 0x7F));
                        }
                    }
                    else
                    {
                        _buffer.Add((byte)((value & 0x3F) | 0xC0));
                        _buffer.Add((byte)(((value >> 6) & 0x7F) | 0x80));
                        _buffer.Add((byte)((value >> 13) & 0x7F));
                    }
                }
                else
                {
                    _buffer.Add((byte)((value & 0x3F) | 0xC0));
                    _buffer.Add((byte)((value >> 6) & 0x7F));
                }
            }
            else
            {
                _buffer.Add((byte)((value & 0x3F) | 0x40));
            }
        }

        /// <summary>SC string: i32 length + UTF-8, -1 length for null.</summary>
        public void AddString(string value)
        {
            if (value == null)
            {
                AddInt(-1);
                return;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            AddInt(bytes.Length);
            _buffer.AddRange(bytes);
        }

        /// <summary>i32 length + raw bytes, -1 length for null.</summary>
        public void AddByteArray(byte[] data)
        {
            if (data == null)
            {
                AddInt(-1);
                return;
            }
            AddInt(data.Length);
            _buffer.AddRange(data);
        }

        public void AddBytes(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException("data");
            }
            _buffer.AddRange(data);
        }

        public byte[] ToArray()
        {
            return _buffer.ToArray();
        }
    }
}
