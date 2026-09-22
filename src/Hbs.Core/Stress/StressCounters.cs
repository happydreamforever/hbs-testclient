using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Hbs.Core.Stress
{
    public class LatencyStats
    {
        public double Min;
        public double Avg;
        public double P50;
        public double P95;
        public double Max;
        public long Count;

        public override string ToString()
        {
            if (Count == 0)
            {
                return "no samples";
            }
            return "min=" + Min.ToString("0") + "ms avg=" + Avg.ToString("0") + "ms p50=" + P50.ToString("0")
                + "ms p95=" + P95.ToString("0") + "ms max=" + Max.ToString("0") + "ms (n=" + Count + ")";
        }
    }

    /// <summary>Thread-safe counters + latency samples shared by both stress engines.</summary>
    public class StressCounters
    {
        private const int MaxSamples = 50000;

        private readonly object _latencyLock = new object();
        private readonly List<double> _latencies = new List<double>();
        private readonly object _statusLock = new object();
        private readonly Dictionary<int, long> _statusCounts = new Dictionary<int, long>();

        public long Attempted;
        public long Connected;
        public long LoggedIn;
        public long AuthFailed;
        public long TransportFailed;
        public long TimedOut;
        public long Hung;
        public long CryptoFailed;
        public long Succeeded;
        public long Failed;
        public long RateLimited;
        public long BytesIn;
        public long BytesOut;

        public void AddLatency(double ms)
        {
            lock (_latencyLock)
            {
                if (_latencies.Count < MaxSamples)
                {
                    _latencies.Add(ms);
                }
            }
        }

        public void AddStatus(int status)
        {
            lock (_statusLock)
            {
                long count;
                _statusCounts.TryGetValue(status, out count);
                _statusCounts[status] = count + 1;
            }
        }

        public Dictionary<int, long> StatusCounts()
        {
            lock (_statusLock)
            {
                return new Dictionary<int, long>(_statusCounts);
            }
        }

        public LatencyStats Latencies()
        {
            double[] snapshot;
            lock (_latencyLock)
            {
                snapshot = _latencies.ToArray();
            }
            LatencyStats stats = new LatencyStats();
            stats.Count = snapshot.Length;
            if (snapshot.Length == 0)
            {
                return stats;
            }
            Array.Sort(snapshot);
            stats.Min = snapshot[0];
            stats.Max = snapshot[snapshot.Length - 1];
            stats.Avg = snapshot.Average();
            stats.P50 = Percentile(snapshot, 0.50);
            stats.P95 = Percentile(snapshot, 0.95);
            return stats;
        }

        private static double Percentile(double[] sorted, double p)
        {
            if (sorted.Length == 1)
            {
                return sorted[0];
            }
            double index = p * (sorted.Length - 1);
            int lo = (int)Math.Floor(index);
            int hi = (int)Math.Ceiling(index);
            if (lo == hi)
            {
                return sorted[lo];
            }
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (index - lo);
        }

        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("attempted=").Append(Attempted);
            sb.Append(" connected=").Append(Connected);
            sb.Append(" loggedIn=").Append(LoggedIn);
            sb.Append(" authFailed=").Append(AuthFailed);
            sb.Append(" transportFailed=").Append(TransportFailed);
            sb.Append(" timedOut=").Append(TimedOut);
            sb.Append(" hung=").Append(Hung);
            sb.Append(" cryptoFailed=").Append(CryptoFailed);
            sb.Append(" rateLimited=").Append(RateLimited);
            sb.Append(" bytesIn=").Append(BytesIn);
            sb.Append(" bytesOut=").Append(BytesOut);
            return sb.ToString();
        }
    }
}
