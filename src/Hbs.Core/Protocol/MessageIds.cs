namespace Hbs.Core.Protocol
{
    /// <summary>Well-known message identifiers in the HBS wire protocol.</summary>
    public static class MessageIds
    {
        // Client → server
        public const int DebugMessage = 10099;
        public const int SessionRequest = 10100;
        public const int Authentication = 10101;
        public const int KeepAlive = 10108;
        public const int GoHome = 14101;
        public const int ExecuteCommands = 14102;
        public const int VisitHome = 14113;
        public const int VisitNpc = 14135;

        // Server → client
        public const int HandshakeSuccess = 20100;
        public const int AuthenticationFailed = 20103;
        public const int AuthenticationOk = 20104;
        public const int KeepAliveOk = 20108;
        public const int OutOfSync = 24104;
        public const int OwnHomeData = 24101;
        public const int VisitedHomeData = 24113;
        public const int ServerError = 24115;
        public const int CanProceed = 24117;
        public const int AllianceData = 24301;

        /// <summary>Post-login burst, in the server's send order
        /// (Authentication.LogUser): AvatarStream, OwnHomeData, AllianceStream,
        /// MegabaseEventInfo, Intel, SabotageCost, MaintenanceInbound,
        /// OnlineProtection, CoopMissionData, CoopMissionConfiguration.
        /// Trader commands (24111) and other optional messages may be interleaved;
        /// LoginAsync returns after OwnHomeData, not after this entire list.</summary>
        public static readonly int[] LoginBurst =
        {
            24411, 24101, 24311, 24351, 24352, 24377, 20171, 24130, 24166, 24353
        };
    }
}
