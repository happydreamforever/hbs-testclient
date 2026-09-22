using System;
using System.Collections.Generic;
using Hbs.Core.Binary;

namespace Hbs.Core.Protocol
{
    /// <summary>An editable message: identifier, version and an ordered field list.</summary>
    public sealed class MessageTemplate
    {
        public MessageTemplate(int identifier, string name, int version, IList<MessageField> fields)
        {
            Identifier = identifier;
            Name = name;
            Version = version;
            Fields = new List<MessageField>(fields);
        }

        public int Identifier { get; private set; }

        public string Name { get; private set; }

        public int Version { get; set; }

        public List<MessageField> Fields { get; private set; }

        /// <summary>Encodes just the payload (the part inside the frame).</summary>
        public byte[] EncodePayload()
        {
            ByteWriter w = new ByteWriter(64);
            for (int i = 0; i < Fields.Count; i++)
            {
                Fields[i].Write(w);
            }
            return w.ToArray();
        }

        /// <summary>Encodes the payload and wraps it in the 7-byte header.</summary>
        public byte[] EncodeFrame()
        {
            return FrameCodec.Encode(Identifier, EncodePayload(), Version);
        }

        public override string ToString()
        {
            return Name + " (" + Identifier + ")";
        }
    }
}
