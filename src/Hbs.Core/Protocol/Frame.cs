namespace Hbs.Core.Protocol
{
    /// <summary>One wire frame: u16 id | u24 length | u16 version | payload.</summary>
    public sealed class Frame
    {
        public Frame(int id, byte[] payload, int version)
        {
            Id = id;
            Payload = payload ?? new byte[0];
            Version = version;
        }

        public int Id { get; private set; }

        public byte[] Payload { get; private set; }

        public int Version { get; private set; }

        public int WireLength
        {
            get { return 7 + Payload.Length; }
        }
    }
}
