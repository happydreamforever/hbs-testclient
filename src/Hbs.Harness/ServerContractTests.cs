using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Harness
{
    /// <summary>
    /// Checks the client against a separately built, actual HBS assembly.
    /// Does not start HBS, invoke gameplay handlers, bind sockets or access a DB.
    /// Device.Process is exercised only with unregistered message identifiers.
    /// </summary>
    public static class ServerContractTests
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static Assembly _server;
        private static int _checks;

        public static int Run(string assemblyPath)
        {
            _checks = 0;
            string fullPath = Path.GetFullPath(assemblyPath);
            Assembly Resolver(AssemblyLoadContext context, AssemblyName name)
            {
                string candidate = Path.Combine(Path.GetDirectoryName(fullPath), name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            }
            AssemblyLoadContext.Default.Resolving += Resolver;
            try
            {
                _server = Assembly.LoadFrom(fullPath);
                Field(Type("UCS.Helpers.ConfigurationManager"), "AppSettings").SetValue(null,
                    new Dictionary<string, string>
                    {
                        { "LogLevel", "0" }, { "UpdateUrl", "https://example.invalid/contracts" },
                        { "startDebugCommand", "false" }, { "enableBaseCommand", "false" },
                        // No test calls persistence. Fail quickly at a closed local
                        // endpoint if a future server decoder unexpectedly does.
                        { "MongoConnectionString", "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=10" },
                        { "MongoDatabaseName", "hbs_test_contracts_disabled" }
                    });
                WriterContracts();
                MessageContracts();
                ServerReplies();
                ReceiveFragments();
                Console.WriteLine("server-contracts: PASS (" + _checks + " assertions; actual "
                    + _server.GetName().Name + "; no server startup, listeners or database)");
                return 0;
            }
            catch (Exception error)
            {
                while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                Console.Error.WriteLine("server-contracts: FAIL after " + _checks + " assertions: " + error);
                return 1;
            }
            finally { AssemblyLoadContext.Default.Resolving -= Resolver; }
        }

        private static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            _checks++;
        }

        private static Type Type(string name) { return _server.GetType(name, true); }
        private static FieldInfo Field(Type type, string name)
        {
            for (; type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(name, All | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }
            throw new MissingFieldException(name);
        }
        private static object Get(object owner, string name) { return Field(owner.GetType(), name).GetValue(owner); }
        private static void Set(object owner, string name, object value) { Field(owner.GetType(), name).SetValue(owner, value); }
        private static object New(string name, params object[] arguments)
        {
            return Activator.CreateInstance(Type(name), All, null, arguments, null);
        }
        private static object Call(object owner, string name, params object[] arguments)
        {
            return owner.GetType().GetMethod(name, All).Invoke(owner, arguments);
        }
        private static object Reader(byte[] bytes) { return New("UCS.Helpers.Binary.Reader", bytes); }
        private static Stream Stream(object reader) { return (Stream)reader.GetType().GetProperty("BaseStream").GetValue(reader); }
        private static object Device(Socket socket) { return New("UCS.Packets.Device", socket); }
        private static byte[] ActualWrite(string name, object value)
        {
            List<byte> bytes = new List<byte>();
            MethodInfo writer = Type("UCS.Helpers.List.Writer").GetMethods(All)
                .Single(method => method.Name == name && method.GetParameters().Length == 2);
            writer.Invoke(null, new[] { (object)bytes, value });
            return bytes.ToArray();
        }

        private static void WriterContracts()
        {
            int[] boundaries = { int.MinValue, -134217729, -134217728, -1048577, -1048576,
                -8193, -8192, -65, -64, -63, -1, 0, 1, 63, 64, 65, 8191, 8192,
                1048575, 1048576, 134217727, 134217728, int.MaxValue };
            Random random = new Random(34021);
            foreach (int value in boundaries.Concat(Enumerable.Range(0, 128).Select(_ => random.Next(int.MinValue, int.MaxValue))))
            {
                ByteWriter writer = new ByteWriter();
                writer.AddInt(value);
                Check(writer.ToArray().SequenceEqual(ActualWrite("AddInt", value)), "actual Writer.AddInt parity " + value);
                Check((int)Call(Reader(writer.ToArray()), "ReadInt32") == value, "actual Reader.ReadInt32 " + value);
                writer = new ByteWriter();
                writer.AddVInt(value);
                Check(writer.ToArray().SequenceEqual(ActualWrite("AddVInt", value)), "actual Writer.AddVInt parity " + value);
            }
            long[] longValues = { long.MinValue, -(1L << 53) - 1, -4294967296L, -1, 0, 1,
                4294967296L, (1L << 53) + 1, long.MaxValue };
            foreach (long value in longValues)
            {
                ByteWriter writer = new ByteWriter(); writer.AddLong(value);
                Check(writer.ToArray().SequenceEqual(ActualWrite("AddLong", value)), "actual Writer.AddLong parity " + value);
                Check((long)Call(Reader(writer.ToArray()), "ReadInt64") == value, "actual Reader.ReadInt64 " + value);
            }
            foreach (string value in new[] { null, "", "ascii", "海岛😀é", "e\u0301", new string('界', 1024) })
            {
                ByteWriter writer = new ByteWriter(); writer.AddString(value);
                byte[] encoded = writer.ToArray();
                Check(encoded.SequenceEqual(ActualWrite("AddString", value)), "actual Writer.AddString UTF8/null parity");
                object reader = Reader(encoded);
                Check(Equals(Call(reader, "ReadString"), value), "actual Reader.ReadString UTF8/null roundtrip");
                Check(Stream(reader).Position == encoded.Length, "actual string reader consumes exact UTF8 byte length");
            }
            foreach (bool value in new[] { false, true })
            {
                ByteWriter writer = new ByteWriter(); writer.AddBool(value);
                Check(writer.ToArray().SequenceEqual(ActualWrite("AddBool", value)), "actual Writer.AddBool parity");
                Check((bool)Call(Reader(writer.ToArray()), "ReadBoolean") == value, "actual boolean decoder matches0/1");
            }
            bool rejected = false;
            try { Call(Reader(new byte[] { 2 }), "ReadBoolean"); }
            catch (TargetInvocationException ex) when (ex.InnerException is NotSupportedException) { rejected = true; }
            Check(rejected, "actual server rejects boolean byte2");
        }

        private static object Decode(string name, MessageTemplate template, object device, IDictionary<string, object> expected)
        {
            byte[] payload = template.EncodePayload();
            object reader = Reader(payload);
            object message = New("UCS.Packets.Messages.Client." + name, device, reader);
            Call(message, "Decode");
            foreach (KeyValuePair<string, object> field in expected)
                Check(Equals(Get(message, field.Key), field.Value), name + " actual decoded field " + field.Key);
            Check(Stream(Get(message, "Reader")).Position == Stream(Get(message, "Reader")).Length,
                name + " consumes exact payload cursor");
            return message;
        }
        private static void Value(MessageTemplate template, string name, string value)
        {
            template.Fields.Single(field => field.Name == name).TextValue = value;
        }
        private static void Null(MessageTemplate template, string name)
        {
            int index = template.Fields.FindIndex(field => field.Name == name);
            template.Fields[index] = new MessageField(name, FieldType.NullString, "");
        }

        private static void MessageContracts()
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                object device = Device(socket);
                MessageTemplate session = TemplateFactory.CreateSessionRequest();
                Value(session, "Unknown", "-2147483648");
                Value(session, "FingerprintSha", "指纹😀");
                Decode("SessionRequest", session, device, new Dictionary<string, object>
                {
                    { "Protocol", 1 }, { "KeyVersion", 1 }, { "MajorVersion", 30 }, { "Unknown", int.MinValue },
                    { "MinorVersion", 125 }, { "FingerprintSha", "指纹😀" }, { "DeviceSo", 0 }, { "Store", 0 }
                });
                Null(session, "FingerprintSha");
                Decode("SessionRequest", session, device, new Dictionary<string, object> { { "FingerprintSha", null } });

                MessageTemplate authentication = TemplateFactory.CreateAuthentication();
                Value(authentication, "UserID", long.MinValue.ToString());
                Value(authentication, "UserToken", "口令😀");
                Value(authentication, "UDID", "u-海岛");
                Value(authentication, "DeviceModel", "模型");
                Null(authentication, "MasterHash");
                Decode("Authentication", authentication, device, new Dictionary<string, object>
                {
                    { "UserID", long.MinValue }, { "UserToken", "口令😀" }, { "MajorVersion", 30 },
                    { "ContentVersion", 1 }, { "MinorVersion", 125 }, { "MasterHash", null },
                    { "UDID", "u-海岛" }, { "OpenUDID", "hbstest:openudid" }, { "DeviceModel", "模型" },
                    { "Region", "eu" }, { "AdvertisingGUID", "" }, { "OSVersion", "10" }
                });
                byte[] authPayload = authentication.EncodePayload();
                GameSessionOptions options = AuthenticationFields.ToLoginOptions(authPayload);
                byte[] wrappedFields = (byte[])typeof(GameSession).GetMethod("EncodeLoginFields", BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { options });
                Check(wrappedFields.SequenceEqual(authPayload), "Builder authentication fields roundtrip through actual LoginAsync encoder with Unicode/nulls");
                Decode("KeepAliveMessage", TemplateFactory.CreateKeepAlive(), device, new Dictionary<string, object>());
                foreach (bool value in new[] { false, true })
                {
                    MessageTemplate home = TemplateFactory.CreateGoHome();
                    Value(home, "UnknownBool", value ? "true" : "false");
                    Decode("GoHomeMessage", home, device, new Dictionary<string, object> { { "UnknownBool", value } });
                }
                MessageTemplate turn = TemplateFactory.CreateExecuteCommands();
                Value(turn, "SubTick", "-2147483648");
                Value(turn, "Checksum", "2147483647");
                Value(turn, "Seed", "-1");
                Value(turn, "BattleEnded", "true");
                Value(turn, "CommandCount (auto)", "500,001122\n502,aabb");
                object decodedTurn = Decode("ExecuteCommandsMessage", turn, device, new Dictionary<string, object>
                {
                    { "SubTick", int.MinValue }, { "Checksum", int.MaxValue }, { "Seed", -1 },
                    { "BattleEnded", true }, { "Count", 2 }
                });
                ByteWriter commandBytes = new ByteWriter();
                commandBytes.AddInt(500); commandBytes.AddBytes(new byte[] { 0, 0x11, 0x22 });
                commandBytes.AddInt(502); commandBytes.AddBytes(new byte[] { 0xaa, 0xbb });
                Check(((byte[])Get(decodedTurn, "Commands")).SequenceEqual(commandBytes.ToArray()), "actual turn decoder preserves raw command bytes");
                MessageTemplate visit = TemplateFactory.CreateVisitHome();
                Value(visit, "PlayerID", long.MinValue.ToString());
                Value(visit, "TileIndex", "-2");
                Decode("VisitHomeMessage", visit, device, new Dictionary<string, object> { { "PlayerID", long.MinValue }, { "TileIndex", -2 } });
            }
        }

        private static void ServerReplies()
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                object device = Device(socket);
                object request = New("UCS.Packets.Messages.Client.SessionRequest", device, Reader(TemplateFactory.CreateSessionRequest().EncodePayload()));
                object handshake = New("UCS.Packets.Messages.Server.HandshakeSuccess", device, request);
                Call(handshake, "Encode");
                ByteWriter expected = new ByteWriter(); expected.AddInt(24); expected.AddBytes(ServerKeys.NonceKey);
                Check(((List<byte>)Get(handshake, "Data")).SequenceEqual(expected.ToArray()), "actual HandshakeSuccess.Encode20100 matches client nonce-key contract");

                byte[] privateKey = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
                byte[] publicKey = GameCrypto.PublicKeyFromPrivate(privateKey);
                byte[] snonce = Enumerable.Range(11, 24).Select(value => (byte)value).ToArray();
                byte[] rnonce = Enumerable.Range(71, 24).Select(value => (byte)value).ToArray();
                object keys = Get(device, "Keys");
                Set(keys, "PublicKey", publicKey); Set(keys, "SNonce", snonce); Set(keys, "RNonce", rnonce);
                Set(device, "PlayerState", Enum.Parse(Type("UCS.Logic.Enums.State"), "LOGIN"));
                object failure = New("UCS.Packets.Messages.Server.Authentication_Failed", device);
                Set(failure, "ErrorCode", 8); Set(failure, "Reason", "升级😀"); Set(failure, "RemainingTime", 37);
                Call(failure, "Encode");
                byte[] body = ((List<byte>)Get(failure, "Data")).ToArray();
                Call(failure, "Encrypt");
                byte[] wire = ((List<byte>)Get(failure, "Data")).ToArray();
                byte[] opened = GameCrypto.PublicBoxDecrypt(wire, GameCrypto.AuthReplyNonce(snonce, publicKey, ServerKeys.PublicKey), ServerKeys.PrivateKey, publicKey);
                Check(opened.Take(24).SequenceEqual(rnonce), "actual boxed20103 carries server RNonce");
                Check(opened.Skip(24).Take(32).SequenceEqual(publicKey), "actual boxed20103 echoes client public key");
                Check(opened.Skip(56).SequenceEqual(body), "client crypto opens actual Authentication_Failed.Encrypt bytes");
                ByteReader reader = new ByteReader(opened, 56);
                Check(reader.ReadInt32() == 8, "client reads actual20103 error code");
                Check(reader.ReadString() == null && reader.ReadString() == null && reader.ReadString() == null, "client reads actual20103 nullable strings");
                Check(reader.ReadString() == "https://example.invalid/contracts" && reader.ReadString() == "升级😀" && reader.ReadInt32() == 37,
                    "client reads actual20103 update/reason/time fields");
            }
        }

        private static void ReceiveFragments()
        {
            // Unknown messages have no handler to invoke: Device.Process only
            // consumes framing, advances SNonce and retains incomplete tails.
            New("UCS.Packets.MessageFactory");
            var registered = (IDictionary<int, Type>)Field(Type("UCS.Packets.MessageFactory"), "Messages").GetValue(null);
            if (registered.ContainsKey(0x7ffe) || registered.ContainsKey(0x7ffd))
                throw new InvalidOperationException("Framing fixture identifiers must remain unregistered; no gameplay handler may run.");
            byte[] first = FrameCodec.Encode(0x7ffe, new byte[] { 1, 2, 3, 4, 5 }, 1);
            byte[] second = FrameCodec.Encode(0x7ffd, new byte[] { 9, 8, 7 }, 2);
            byte[] wire = first.Concat(second).ToArray();
            for (int split = 1; split < wire.Length; split++)
            {
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                using (SocketAsyncEventArgs args = new SocketAsyncEventArgs())
                {
                    object device = Device(socket);
                    object token = New("UCS.Core.Network.Token", args, device);
                    List<byte> packet = (List<byte>)Get(token, "Packet");
                    packet.AddRange(wire.Take(split));
                    Call(device, "Process", packet.ToArray());
                    int consumed = split >= first.Length ? first.Length : 0;
                    Check(packet.SequenceEqual(wire.Take(split).Skip(consumed)), "actual Device.Process retains exact fragmented tail at " + split);
                    Check(((byte[])Get(Get(device, "Keys"), "SNonce"))[0] == (consumed == 0 ? 0 : 2), "actual incomplete receive advances nonce only for complete frame at " + split);
                    packet.AddRange(wire.Skip(split));
                    Call(device, "Process", packet.ToArray());
                    Check(packet.Count == 0, "actual Token.KeepTail clears fully consumed frames at " + split);
                    Check(((byte[])Get(Get(device, "Keys"), "SNonce"))[0] == 4, "actual two consumed frames advance nonce exactly twice at " + split);
                }
            }
        }
    }
}
