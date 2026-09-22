namespace Hbs.Core.Stress
{
    /// <summary>One row of the per-session/request CSV export.</summary>
    public class SessionRecord
    {
        public int Index;

        public string Kind;

        public string Outcome;

        public double ConnectMs;

        public double RequestMs;

        public double TotalMs;

        public long BytesIn;

        public long BytesOut;

        public int Status;

        public string Detail;
    }
}
