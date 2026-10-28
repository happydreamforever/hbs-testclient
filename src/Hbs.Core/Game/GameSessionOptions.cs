namespace Hbs.Core.Game
{
    public class GameSessionOptions
    {
        public string Host { get; set; }

        public int Port { get; set; }

        /// <summary>Wrap the game TCP connection in TLS. Direct TCP is the default.</summary>
        public bool UseTls { get; set; }

        /// <summary>Certificate/SNI name; defaults to Host when not specified.</summary>
        public string TlsServerName { get; set; }

        /// <summary>Optional SHA256 of the complete DER certificate. A matching pin
        /// permits private/self-signed trust, but the server name and certificate
        /// validity dates must still match.</summary>
        public string TlsCertificateSha256 { get; set; }

        public int TlsHandshakeTimeoutMs { get; set; }

        // --- 10101 login fields (Authentication.Decode order) ---
        public long UserID { get; set; }

        public string UserToken { get; set; }

        public int MajorVersion { get; set; }

        public int ContentVersion { get; set; }

        public int MinorVersion { get; set; }

        public string MasterHash { get; set; }

        public string UDID { get; set; }

        public string OpenUDID { get; set; }

        public string DeviceModel { get; set; }

        public string MacAddress { get; set; }

        public string Region { get; set; }

        public string AdvertisingGUID { get; set; }

        public string OSVersion { get; set; }

        public string AndroidDeviceID { get; set; }

        // --- 10100 session fields ---
        public int Protocol { get; set; }

        public int KeyVersion { get; set; }

        public string FingerprintSha { get; set; }

        public int DeviceSo { get; set; }

        public int Store { get; set; }

        public int SessionUnknown { get; set; }

        // --- timings ---
        public int ConnectTimeoutMs { get; set; }

        public int HandshakeTimeoutMs { get; set; }

        /// <summary>How long to keep waiting for the post-login message burst (OwnHomeData).</summary>
        public int BurstTimeoutMs { get; set; }

        public int MessageTimeoutMs { get; set; }

        /// <summary>Skip the 10100 handshake entirely (probe: the server never gates 10101 on it).</summary>
        public bool SkipSessionRequest { get; set; }

        /// <summary>Wait for the post-login burst (OwnHomeData 24101) before returning from LoginAsync.</summary>
        public bool WaitForBurst { get; set; }

        // --- deterministic test hooks (null = generate randomly) ---
        public byte[] FixedPrivateKey { get; set; }

        public byte[] FixedSNonce { get; set; }

        public static GameSessionOptions CreateDefault(string host, int port, long userId, string userToken)
        {
            return new GameSessionOptions
            {
                Host = host,
                Port = port,
                UseTls = false,
                TlsHandshakeTimeoutMs = 10000,
                UserID = userId,
                UserToken = userToken,
                MajorVersion = 30,
                ContentVersion = 1,
                MinorVersion = 125,
                MasterHash = "",
                UDID = "hbstest-udid",
                OpenUDID = "hbstest-openudid",
                DeviceModel = "HbsTestClient",
                MacAddress = "",
                Region = "eu",
                AdvertisingGUID = "",
                OSVersion = "10",
                AndroidDeviceID = "",
                Protocol = 1,
                KeyVersion = 1,
                FingerprintSha = "",
                DeviceSo = 0,
                Store = 0,
                SessionUnknown = 0,
                ConnectTimeoutMs = 8000,
                HandshakeTimeoutMs = 10000,
                BurstTimeoutMs = 4000,
                MessageTimeoutMs = 10000,
                WaitForBurst = true
            };
        }
    }
}
