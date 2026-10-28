using System.Collections.Generic;

namespace Hbs.Core.Game
{
    public enum LoginOutcome
    {
        LoggedIn,
        /// <summary>Server answered 20103 (bad version, ban, maintenance, ...).</summary>
        AuthFailed,
        /// <summary>Handshake broke before 20104/20103 (no 20100, junk frame, ...).</summary>
        SessionFailed,
        /// <summary>Socket-level failure (reset, closed, IO error).</summary>
        TransportFailed,
        /// <summary>A stage did not answer within its timeout.</summary>
        TimedOut,
        /// <summary>Connected but the server never answered 10100 — the SAEA-pool-exhaustion signature.</summary>
        Hung
    }

    public class LoginResult
    {
        public LoginOutcome Outcome { get; set; }

        public bool Success
        {
            get { return Outcome == LoginOutcome.LoggedIn; }
        }

        public long PlayerId { get; set; }

        public string ServerToken { get; set; }

        /// <summary>20103 fields.</summary>
        public int ErrorCode { get; set; }

        public string Reason { get; set; }

        public string ContentUrl { get; set; }

        public string UpdateUrl { get; set; }

        public int RemainingTime { get; set; }

        /// <summary>Message ids received after 20104 up to and including OwnHomeData (or whatever arrived).</summary>
        public List<int> BurstIds { get; set; }

        public double HandshakeMs { get; set; }

        public double TotalMs { get; set; }

        public string Error { get; set; }

        public static LoginResult Fail(LoginOutcome outcome, string error)
        {
            return new LoginResult { Outcome = outcome, Error = error };
        }
    }
}
