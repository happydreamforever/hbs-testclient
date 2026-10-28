using System;
using System.Collections.Generic;
using Hbs.Core.Binary;

namespace Hbs.Core.Protocol
{
    /// <summary>
    /// Encodes/decodes the 7-byte Supercell framing: u16 BE id, u24 BE length,
    /// u16 BE version, then the payload. Several frames may share one TCP
    /// segment; DecodeBuffer stops at the first incomplete (trailing) frame
    /// so the caller can keep the remainder for the next receive.
    /// </summary>
    public static class FrameCodec
    {
        public const int HeaderLength = 7;
        public const int MaxPayloadLength = 0xFFFFFF;

        public static byte[] Encode(Frame frame)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            ValidateHeader(frame.Id, frame.Payload.Length, frame.Version);
            ByteWriter w = new ByteWriter(HeaderLength + frame.Payload.Length);
            w.AddUShort((ushort)frame.Id);
            w.AddUInt24(frame.Payload.Length);
            w.AddUShort((ushort)frame.Version);
            w.AddBytes(frame.Payload);
            return w.ToArray();
        }

        public static byte[] Encode(int id, byte[] payload, int version)
        {
            return Encode(new Frame(id, payload, version));
        }

        /// <summary>Concatenates several frames into a single write (coalesced probe).</summary>
        public static byte[] EncodeAll(IList<Frame> frames)
        {
            if (frames == null) throw new ArgumentNullException("frames");
            ByteWriter w = new ByteWriter(256);
            for (int i = 0; i < frames.Count; i++)
            {
                w.AddBytes(Encode(frames[i]));
            }
            return w.ToArray();
        }

        /// <summary>
        /// Parses complete frames from buffer[offset, offset+count). Returns false if not
        /// even a header fits or the payload is incomplete; consumed is the number of
        /// bytes used by complete frames (0 when nothing complete).
        /// </summary>
        public static bool TryDecode(byte[] buffer, int offset, int count, out List<Frame> frames, out int consumed)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException("offset");
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException("count");
            frames = new List<Frame>();
            consumed = 0;
            int pos = offset;
            int end = offset + count;
            while (true)
            {
                if (end - pos < HeaderLength)
                {
                    break;
                }
                int id = (buffer[pos] << 8) | buffer[pos + 1];
                int length = (buffer[pos + 2] << 16) | (buffer[pos + 3] << 8) | buffer[pos + 4];
                int version = (buffer[pos + 5] << 8) | buffer[pos + 6];
                if (end - pos - HeaderLength < length)
                {
                    break; // incomplete payload, wait for more bytes
                }
                byte[] payload = new byte[length];
                Array.Copy(buffer, pos + HeaderLength, payload, 0, length);
                frames.Add(new Frame(id, payload, version));
                pos += HeaderLength + length;
            }
            consumed = pos - offset;
            return frames.Count > 0;
        }

        // Also used before session encryption so rejected frames cannot consume
        // a nonce without putting the corresponding frame on the wire.
        internal static void ValidateHeader(int id, int payloadLength, int version)
        {
            if (id < 0 || id > ushort.MaxValue) throw new ArgumentOutOfRangeException("id", "Frame ID must fit an unsigned 16-bit field.");
            if (version < 0 || version > ushort.MaxValue) throw new ArgumentOutOfRangeException("version", "Frame version must fit an unsigned 16-bit field.");
            if (payloadLength < 0 || payloadLength > MaxPayloadLength) throw new ArgumentOutOfRangeException("payloadLength", "Frame payload must fit an unsigned 24-bit length.");
        }
    }
}
