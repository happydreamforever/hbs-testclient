using System.Collections.Generic;

namespace Hbs.Core.Protocol
{
    /// <summary>Built-in message templates mirroring the server's Decode() methods byte for byte.</summary>
    public static class TemplateFactory
    {
        public static List<MessageTemplate> CreateBuiltins()
        {
            List<MessageTemplate> templates = new List<MessageTemplate>();
            templates.Add(CreateSessionRequest());
            templates.Add(CreateAuthentication());
            templates.Add(CreateKeepAlive());
            templates.Add(CreateGoHome());
            templates.Add(CreateExecuteCommands());
            templates.Add(CreateVisitHome());
            templates.Add(CreateCustom());
            return templates;
        }

        public static MessageTemplate CreateSessionRequest()
        {
            return new MessageTemplate(MessageIds.SessionRequest, "SessionRequest", 1, new List<MessageField>
            {
                new MessageField("Protocol", FieldType.Int32, "1"),
                new MessageField("KeyVersion", FieldType.Int32, "1"),
                new MessageField("MajorVersion", FieldType.Int32, "30"),
                new MessageField("Unknown", FieldType.Int32, "0"),
                new MessageField("MinorVersion", FieldType.Int32, "125"),
                new MessageField("FingerprintSha", FieldType.String, ""),
                new MessageField("DeviceSo", FieldType.Int32, "0"),
                new MessageField("Store", FieldType.Int32, "0")
            });
        }

        /// <summary>
        /// The login fields only (exactly what Authentication.Decode reads inside the
        /// boxed payload). These bytes are not a complete 10101 wire payload.
        /// GameSession.LoginAsync supplies the public-key/nonce/box wrapper;
        /// the generic SendFrame path does not add that login wrapper.
        /// </summary>
        public static MessageTemplate CreateAuthentication()
        {
            return new MessageTemplate(MessageIds.Authentication, "Authentication (login fields)", 1, new List<MessageField>
            {
                new MessageField("UserID", FieldType.Int64, "0"),
                new MessageField("UserToken", FieldType.String, ""),
                new MessageField("MajorVersion", FieldType.Int32, "30"),
                new MessageField("ContentVersion", FieldType.Int32, "1"),
                new MessageField("MinorVersion", FieldType.Int32, "125"),
                new MessageField("MasterHash", FieldType.String, ""),
                new MessageField("UDID", FieldType.String, "hbstest:udid"),
                new MessageField("OpenUDID", FieldType.String, "hbstest:openudid"),
                new MessageField("DeviceModel", FieldType.String, "HbsTestClient"),
                new MessageField("MacAddress (unused)", FieldType.String, ""),
                new MessageField("Region", FieldType.String, "eu"),
                new MessageField("AdvertisingGUID", FieldType.String, ""),
                new MessageField("OSVersion", FieldType.String, "10"),
                new MessageField("AndroidDeviceID (unused)", FieldType.String, "")
            });
        }

        public static MessageTemplate CreateKeepAlive()
        {
            return new MessageTemplate(MessageIds.KeepAlive, "KeepAlive", 1, new List<MessageField>());
        }

        public static MessageTemplate CreateGoHome()
        {
            return new MessageTemplate(MessageIds.GoHome, "GoHome", 1, new List<MessageField>
            {
                new MessageField("UnknownBool", FieldType.Bool, "1")
            });
        }

        public static MessageTemplate CreateExecuteCommands()
        {
            return new MessageTemplate(MessageIds.ExecuteCommands, "ExecuteCommands", 1, new List<MessageField>
            {
                new MessageField("SubTick", FieldType.Int32, "0"),
                new MessageField("Checksum", FieldType.Int32, "0"),
                new MessageField("Seed", FieldType.Int32, "0"),
                new MessageField("BattleEnded", FieldType.Bool, "false"),
                new MessageField("CommandCount (auto)", FieldType.Commands, "")
            });
        }

        public static MessageTemplate CreateVisitHome()
        {
            return new MessageTemplate(MessageIds.VisitHome, "VisitHome", 1, new List<MessageField>
            {
                new MessageField("PlayerID", FieldType.Int64, "0"),
                new MessageField("TileIndex", FieldType.Int32, "0")
            });
        }

        public static MessageTemplate CreateCustom()
        {
            return new MessageTemplate(0, "Custom (set id)", 1, new List<MessageField>
            {
                new MessageField("BodyHex", FieldType.ByteArrayHex, "")
            });
        }
    }
}
