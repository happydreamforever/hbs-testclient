using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Hbs.Core.Protocol;

namespace Hbs.Core.Scenarios
{
    public enum ScenarioStepKind { Send, Delay, Loop }

    public sealed class ScenarioProject
    {
        public int Version { get; set; } = 1;
        public List<ScenarioDefinition> Scenarios { get; set; } = new List<ScenarioDefinition>();
    }

    public sealed class ScenarioDefinition
    {
        public string Name { get; set; } = "Scenario";
        public List<ScenarioStep> Steps { get; set; } = new List<ScenarioStep>();
    }

    public sealed class ScenarioStep
    {
        public string Name { get; set; } = "Step";
        public ScenarioStepKind Kind { get; set; }
        public int MessageId { get; set; }
        public int Version { get; set; } = 1;
        public List<MessageField> Fields { get; set; } = new List<MessageField>();
        public int ExpectedReplyId { get; set; }
        public int TimeoutMs { get; set; } = 3000;
        public int DelayMs { get; set; }
        public int RepeatCount { get; set; } = 1;
        public int DurationMs { get; set; }
        public List<ScenarioStep> Children { get; set; } = new List<ScenarioStep>();
    }

    public sealed class ScenarioAccount
    {
        public long PlayerId { get; set; }
        public string Token { get; set; }
        public string ScenarioName { get; set; }
    }

    public sealed class ScenarioRunOptions
    {
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 9339;
        public bool UseTls { get; set; }
        public string TlsServerName { get; set; }
        public string TlsCertificateSha256 { get; set; }
        public int TlsHandshakeTimeoutMs { get; set; } = 10000;
        public int MaxConcurrent { get; set; } = 4;
        public int RampPerSecond { get; set; } = 4;
        public int ConnectTimeoutMs { get; set; } = 8000;
        public int HandshakeTimeoutMs { get; set; } = 10000;
        public int BurstTimeoutMs { get; set; } = 4000;
        public int MaxStepsPerUser { get; set; } = 100000;
        public string CsvPath { get; set; }
        public IDictionary<long, CancellationToken> UserCancellationTokens { get; set; } = new Dictionary<long, CancellationToken>();

        public static ScenarioRunOptions CreateDefault(string host = "127.0.0.1", int port = 9339)
        { return new ScenarioRunOptions { Host = host, Port = port }; }
    }

    public sealed class ScenarioUserResult
    {
        public long PlayerId { get; set; }
        public string ScenarioName { get; set; }
        public string Outcome { get; set; }
        public string Error { get; set; }
        public long MessagesSent { get; set; }
        public long StepsCompleted { get; set; }
        public long LoopsCompleted { get; set; }
        public long Timeouts { get; set; }
        public long CryptoFailures { get; set; }
        public double ElapsedMs { get; set; }
    }

    public sealed class ScenarioRunResult
    {
        public List<ScenarioUserResult> Users { get; set; } = new List<ScenarioUserResult>();
        public double ElapsedMs { get; set; }
        public bool Canceled { get; set; }

        public override string ToString()
        {
            int completed = 0, failed = 0, canceled = 0;
            long messages = 0, steps = 0;
            foreach (ScenarioUserResult user in Users)
            {
                if (user.Outcome == "Completed") completed++;
                else if (user.Outcome == "Canceled") canceled++;
                else failed++;
                messages += user.MessagesSent; steps += user.StepsCompleted;
            }
            return "users=" + Users.Count + " completed=" + completed + " failed=" + failed + " canceled=" + canceled
                + " messages=" + messages + " steps=" + steps + " elapsed_ms=" + ElapsedMs.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    public sealed class ScenarioRunEvent
    {
        public int UserIndex { get; set; }
        public long PlayerId { get; set; }
        public string ScenarioName { get; set; }
        public string StepPath { get; set; }
        public string State { get; set; }
        public string Detail { get; set; }
        public int MessageId { get; set; }
        public int ReplyId { get; set; }
        public long MessagesSent { get; set; }
        public long StepsCompleted { get; set; }
        public long LoopsCompleted { get; set; }
        public long Timeouts { get; set; }
        public double LatencyMs { get; set; }
        public double ElapsedMs { get; set; }
    }
}
