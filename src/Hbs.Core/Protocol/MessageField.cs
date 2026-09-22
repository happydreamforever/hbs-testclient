using System;
using System.Collections.Generic;
using System.Globalization;
using Hbs.Core.Binary;

namespace Hbs.Core.Protocol
{
    public sealed class CommandEntry
    {
        public int Id { get; set; }

        /// <summary>Raw command body bytes (after the i32 command id).</summary>
        public byte[] Body { get; set; }
    }

    /// <summary>One editable field of a message template. The UI edits TextValue; Write turns it into bytes.</summary>
    public sealed class MessageField
    {
        public MessageField(string name, FieldType type, string textValue)
        {
            Name = name;
            Type = type;
            TextValue = textValue ?? string.Empty;
        }

        public string Name { get; private set; }

        public FieldType Type { get; private set; }

        /// <summary>
        /// UI representation. For Commands: one "&lt;id&gt;,&lt;hexbody&gt;" per line.
        /// ByteArrayHex: hex, spaces/dashes tolerated. Bool: "true"/"false"/"1"/"0".
        /// </summary>
        public string TextValue { get; set; }

        public void Write(ByteWriter w)
        {
            string text = TextValue == null ? string.Empty : TextValue.Trim();
            switch (Type)
            {
                case FieldType.Int32:
                    w.AddInt(ParseInt(text));
                    break;
                case FieldType.Int64:
                    w.AddLong(ParseLong(text));
                    break;
                case FieldType.UInt24:
                    w.AddUInt24((int)(ParseLong(text) & 0xFFFFFF));
                    break;
                case FieldType.UInt16:
                    w.AddUShort((ushort)(ParseLong(text) & 0xFFFF));
                    break;
                case FieldType.Bool:
                    w.AddBool(ParseBool(text));
                    break;
                case FieldType.String:
                    w.AddString(TextValue == null ? "" : TextValue);
                    break;
                case FieldType.NullString:
                    w.AddString(null);
                    break;
                case FieldType.ByteArrayHex:
                    w.AddBytes(ParseHex(text));
                    break;
                case FieldType.VInt:
                    w.AddVInt(ParseInt(text));
                    break;
                case FieldType.RawByte:
                    w.AddByte((int)(ParseLong(text) & 0xFF));
                    break;
                case FieldType.Commands:
                    WriteCommands(w);
                    break;
                default:
                    throw new InvalidOperationException("Unknown field type " + Type);
            }
        }

        private void WriteCommands(ByteWriter w)
        {
            List<CommandEntry> commands = ParseCommands(TextValue);
            w.AddInt(commands.Count);
            for (int i = 0; i < commands.Count; i++)
            {
                w.AddInt(commands[i].Id);
                w.AddBytes(commands[i].Body ?? new byte[0]);
            }
        }

        public static List<CommandEntry> ParseCommands(string text)
        {
            List<CommandEntry> result = new List<CommandEntry>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }
                int comma = trimmed.IndexOf(',');
                string idPart = comma < 0 ? trimmed : trimmed.Substring(0, comma);
                string bodyPart = comma < 0 ? "" : trimmed.Substring(comma + 1);
                CommandEntry entry = new CommandEntry();
                entry.Id = ParseInt(idPart);
                entry.Body = ParseHex(bodyPart);
                result.Add(entry);
            }
            return result;
        }

        public static int ParseInt(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }
            return (int)ParseLong(text);
        }

        public static long ParseLong(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }
            text = text.Trim();
            long value;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
            {
                bool neg = text.StartsWith("-");
                long mag = long.Parse(neg ? text.Substring(3) : text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return neg ? -mag : mag;
            }
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                throw new FormatException("Not an integer: \"" + text + "\"");
            }
            return value;
        }

        public static bool ParseBool(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            text = text.Trim();
            if (text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (text == "0" || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            throw new FormatException("Not a bool: \"" + text + "\"");
        }

        public static byte[] ParseHex(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new byte[0];
            }
            string hex = text.Replace(" ", string.Empty).Replace("-", string.Empty).Replace("\n", string.Empty).Replace("\r", string.Empty);
            if (hex.Length % 2 != 0)
            {
                throw new FormatException("Hex string must have an even length: \"" + text + "\"");
            }
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            return bytes;
        }
    }
}
