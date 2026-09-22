using System;

namespace Hbs.Core.Game
{
    /// <summary>
    /// A 24-byte Supercell nonce. Increment ripples little-endian, exactly like
    /// the server's UCS.Helpers.Utils.Increment: +2 per call by default — once
    /// per frame. Missing a single frame desyncs the session, so this is the
    /// component to keep exact.
    /// </summary>
    public sealed class NonceCounter
    {
        private readonly byte[] _nonce;

        public NonceCounter()
        {
            _nonce = new byte[24];
        }

        public NonceCounter(byte[] initial)
        {
            if (initial == null || initial.Length != 24)
            {
                throw new ArgumentException("Nonce must be exactly 24 bytes.");
            }
            _nonce = (byte[])initial.Clone();
        }

        /// <summary>Advances by +2 little-endian (timesToIncrease defaults to 2, mirroring the server).</summary>
        public void Increment(int timesToIncrease = 2)
        {
            for (int i = 0; i < timesToIncrease; i++)
            {
                ushort carry = 1;
                for (uint index = 0; index < _nonce.Length; index++)
                {
                    carry += _nonce[index];
                    _nonce[index] = (byte)carry;
                    carry >>= 8;
                }
            }
        }

        public byte[] ToArray()
        {
            return (byte[])_nonce.Clone();
        }

        public override string ToString()
        {
            return ToHex(_nonce);
        }

        internal static string ToHex(byte[] bytes)
        {
            char[] c = new char[bytes.Length * 2];
            const string hexChars = "0123456789ABCDEF";
            for (int i = 0; i < bytes.Length; i++)
            {
                c[i * 2] = hexChars[bytes[i] >> 4];
                c[i * 2 + 1] = hexChars[bytes[i] & 0xF];
            }
            return new string(c);
        }
    }
}
