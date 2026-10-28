using System;
using System.IO;
using System.Text;

namespace Hbs.Core.Binary
{
    /// <summary>
    /// Big-endian Supercell-style reader. Mirrors UCS.Helpers.Binary.Reader:
    /// strings are i32 length + UTF-8 (-1 = null), booleans throw on anything
    /// but 0/1, Int24 is an unsigned 24-bit big-endian read.
    /// </summary>
    public sealed class ByteReader
    {
        private readonly byte[] _buffer;
        private int _position;

        public ByteReader(byte[] buffer)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException("buffer");
            }
            _buffer = buffer;
        }

        public ByteReader(byte[] buffer, int startPosition)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException("buffer");
            }
            if (startPosition < 0 || startPosition > buffer.Length)
            {
                throw new ArgumentOutOfRangeException("startPosition");
            }
            _buffer = buffer;
            _position = startPosition;
        }

        public int Position
        {
            get { return _position; }
        }

        public int Length
        {
            get { return _buffer.Length; }
        }

        public int Remaining
        {
            get { return _buffer.Length - _position; }
        }

        public bool EndOfStream
        {
            get { return _position >= _buffer.Length; }
        }

        private void EnsureAvailable(int count)
        {
            if (count < 0 || count > _buffer.Length - _position)
            {
                throw new EndOfStreamException("Need " + count + " byte(s) at offset " + _position + ", only " + Remaining + " left.");
            }
        }

        public byte ReadByte()
        {
            EnsureAvailable(1);
            return _buffer[_position++];
        }

        /// <summary>Strict like the server: only 0/1 are legal, anything else throws.</summary>
        public bool ReadBoolean()
        {
            byte b = ReadByte();
            if (b == 0)
            {
                return false;
            }
            if (b == 1)
            {
                return true;
            }
            throw new FormatException("Attempted to read a byte [" + b + "] and convert it to boolean, but it is out of boolean range.");
        }

        public ushort ReadUInt16()
        {
            EnsureAvailable(2);
            ushort v = (ushort)((_buffer[_position] << 8) | _buffer[_position + 1]);
            _position += 2;
            return v;
        }

        public short ReadInt16()
        {
            return unchecked((short)ReadUInt16());
        }

        public int ReadInt24()
        {
            EnsureAvailable(3);
            int v = (_buffer[_position] << 16) | (_buffer[_position + 1] << 8) | _buffer[_position + 2];
            _position += 3;
            return v;
        }

        public uint ReadUInt24()
        {
            return (uint)ReadInt24();
        }

        public uint ReadUInt32()
        {
            EnsureAvailable(4);
            uint v = ((uint)_buffer[_position] << 24)
                   | ((uint)_buffer[_position + 1] << 16)
                   | ((uint)_buffer[_position + 2] << 8)
                   | _buffer[_position + 3];
            _position += 4;
            return v;
        }

        public int ReadInt32()
        {
            return unchecked((int)ReadUInt32());
        }

        public ulong ReadUInt64()
        {
            EnsureAvailable(8);
            ulong v = 0;
            for (int i = 0; i < 8; i++)
            {
                v = (v << 8) | _buffer[_position + i];
            }
            _position += 8;
            return v;
        }

        public long ReadInt64()
        {
            return unchecked((long)ReadUInt64());
        }

        /// <summary>SC string: i32 length + UTF-8. -1 (or anything &lt; -1, or longer than the buffer) yields null.</summary>
        public string ReadString()
        {
            int len = ReadInt32();
            if (len == -1 || len < -1 || len > Remaining)
            {
                return null;
            }
            string s = Encoding.UTF8.GetString(_buffer, _position, len);
            _position += len;
            return s;
        }

        public byte[] ReadBytes(int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException("count");
            }
            EnsureAvailable(count);
            byte[] outBytes = new byte[count];
            Array.Copy(_buffer, _position, outBytes, 0, count);
            _position += count;
            return outBytes;
        }

        /// <summary>i32 length + bytes; -1 or negative yields null (mirrors Reader.ReadArray).</summary>
        public byte[] ReadArray()
        {
            int len = ReadInt32();
            if (len == -1 || len < -1 || len > Remaining)
            {
                return null;
            }
            return ReadBytes(len);
        }

        public byte[] ReadBytesToEnd()
        {
            return ReadBytes(Remaining);
        }
    }
}
