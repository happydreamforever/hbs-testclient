namespace Hbs.Core.Game
{
    public enum SessionState
    {
        Disconnected,
        Connecting,
        /// <summary>TCP established, nothing sent yet.</summary>
        Connected,
        /// <summary>10100 sent, waiting for 20100.</summary>
        SessionSent,
        /// <summary>20100 received.</summary>
        SessionOk,
        /// <summary>10101 sent, waiting for 20104/20103.</summary>
        LoginSent,
        /// <summary>20104 received, SecretBox phase active.</summary>
        Logged,
        /// <summary>20103 received or fatal protocol error.</summary>
        LoginFailed,
        /// <summary>Socket closed (by us or the server).</summary>
        Closed
    }
}
