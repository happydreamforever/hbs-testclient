using System;
using System.IO;
using Hbs.Core.Binary;
using Hbs.Core.Game;

namespace Hbs.Core.Protocol
{
    /// <summary>Reads the inner 10101 fields for LoginAsync, which adds the crypto envelope.</summary>
    public static class AuthenticationFields
    {
        /// <summary>Use with an already-connected session; transport settings are not in this payload.</summary>
        public static GameSessionOptions ToLoginOptions(byte[] payload)
        {
            ByteReader reader = new ByteReader(payload);
            GameSessionOptions options = GameSessionOptions.CreateDefault(string.Empty, 0,
                reader.ReadInt64(), reader.ReadString());
            options.MajorVersion = reader.ReadInt32();
            options.ContentVersion = reader.ReadInt32();
            options.MinorVersion = reader.ReadInt32();
            options.MasterHash = reader.ReadString();
            options.UDID = reader.ReadString();
            options.OpenUDID = reader.ReadString();
            options.DeviceModel = reader.ReadString();
            options.MacAddress = reader.ReadString();
            options.Region = reader.ReadString();
            options.AdvertisingGUID = reader.ReadString();
            options.OSVersion = reader.ReadString();
            options.AndroidDeviceID = reader.ReadString();
            if (!reader.EndOfStream)
                throw new InvalidDataException("Authentication fields contain unexpected trailing bytes. Use raw send for malformed-packet probes.");
            return options;
        }
    }
}
