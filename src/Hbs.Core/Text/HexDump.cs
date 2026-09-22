using System;
using System.Text;

namespace Hbs.Core.Text
{
    /// <summary>Hex helpers for the log/preview panes.</summary>
    public static class HexDump
    {
        public static string ToHex(byte[] bytes)
        {
            if (bytes == null)
            {
                return "<null>";
            }
            return ToHex(bytes, 0, bytes.Length);
        }

        public static string ToHex(byte[] bytes, int offset, int count)
        {
            if (bytes == null)
            {
                return "<null>";
            }
            StringBuilder sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
            {
                sb.Append(bytes[offset + i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static byte[] FromHex(string hex)
        {
            return Protocol.MessageField.ParseHex(hex);
        }

        /// <summary>Classic 16-bytes-per-row offset/hex/ASCII dump.</summary>
        public static string Dump(byte[] bytes, int maxBytes)
        {
            if (bytes == null)
            {
                return "<null>";
            }
            int shown = Math.Min(bytes.Length, maxBytes);
            StringBuilder sb = new StringBuilder();
            for (int row = 0; row < shown; row += 16)
            {
                sb.Append(row.ToString("x8"));
                sb.Append("  ");
                for (int i = 0; i < 16; i++)
                {
                    if (row + i < shown)
                    {
                        sb.Append(bytes[row + i].ToString("x2"));
                        sb.Append(' ');
                    }
                    else
                    {
                        sb.Append("   ");
                    }
                    if (i == 7)
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(' ');
                for (int i = 0; i < 16 && row + i < shown; i++)
                {
                    byte b = bytes[row + i];
                    sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                sb.Append('\n');
            }
            if (bytes.Length > shown)
            {
                sb.Append("... (").Append(bytes.Length - shown).Append(" more bytes)").Append('\n');
            }
            return sb.ToString();
        }
    }
}
