using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Hbs.Core.Protocol;
using Hbs.Core.WebApi;

namespace Hbs.Core.Scenarios
{
    /// <summary>Portable scenario JSON, account CSV and strict preflight validation.</summary>
    public static class ScenarioCodec
    {
        public const int MaxDepth = 8;
        public const int MaxNodes = 4096;
        public const int MaxExpandedSteps = 1000000;
        public const int MaxAccounts = 10000;
        private const int MaxJsonCharacters = 8 * 1024 * 1024;
        private const int MaxPayloadBytes = 1024 * 1024 - 16;

        public static ScenarioProject CreateExample()
        {
            ScenarioStep keepalive = new ScenarioStep { Name = "Keepalive", Kind = ScenarioStepKind.Send,
                MessageId = MessageIds.KeepAlive, ExpectedReplyId = MessageIds.KeepAliveOk };
            ScenarioStep loop = new ScenarioStep { Name = "Visit loop", Kind = ScenarioStepKind.Loop, RepeatCount = 20 };
            loop.Children.Add(keepalive);
            loop.Children.Add(new ScenarioStep { Name = "Pause", Kind = ScenarioStepKind.Delay, DelayMs = 1000 });
            ScenarioStep visit = new ScenarioStep { Name = "Visit own home", Kind = ScenarioStepKind.Send,
                MessageId = MessageIds.VisitHome, ExpectedReplyId = MessageIds.VisitedHomeData,
                Fields = new List<MessageField> { new MessageField("PlayerID", FieldType.Int64, "${playerId}"),
                    new MessageField("TileIndex", FieldType.Int32, "0") } };
            loop.Children.Add(visit);
            loop.Children.Add(new ScenarioStep { Name = "Go home", Kind = ScenarioStepKind.Send,
                MessageId = MessageIds.GoHome, ExpectedReplyId = MessageIds.OwnHomeData,
                Fields = new List<MessageField> { new MessageField("UnknownBool", FieldType.Bool, "true") } });
            ScenarioDefinition scenario = new ScenarioDefinition { Name = "Visit own home example" };
            scenario.Steps.Add(loop);
            ScenarioProject project = new ScenarioProject(); project.Scenarios.Add(scenario);
            return project;
        }

        public static string Serialize(ScenarioProject project)
        {
            Validate(project);
            string json = MiniJson.Serialize(new Dictionary<string, object> {
                { "version", project.Version }, { "scenarios", project.Scenarios.Select(s => (object)new Dictionary<string, object> {
                    { "name", s.Name }, { "steps", s.Steps.Select(StepObject).ToList() }
                }).ToList() }
            });
            if (json.Length > MaxJsonCharacters) throw new FormatException("Scenario JSON exceeds 8 MiB characters.");
            return json;
        }

        public static ScenarioProject Deserialize(string json)
        {
            PreflightJson(json);
            Dictionary<string, object> root = MiniJson.ParseObject(json);
            ScenarioProject project = new ScenarioProject { Version = Integer(root, "version", 1) };
            int nodes = 0;
            foreach (object raw in Array(root, "scenarios"))
            {
                Dictionary<string, object> item = Object(raw);
                ScenarioDefinition scenario = new ScenarioDefinition { Name = Text(item, "name", null), Steps = ReadSteps(Array(item, "steps"), 0, ref nodes) };
                project.Scenarios.Add(scenario);
            }
            Validate(project);
            return project;
        }

        public static void Validate(ScenarioProject project, IList<ScenarioAccount> accounts = null)
        {
            if (project == null) throw new ArgumentNullException("project");
            if (project.Version != 1) throw new FormatException("Unsupported scenario project version; expected 1.");
            if (project.Scenarios == null || project.Scenarios.Count < 1 || project.Scenarios.Count > 128)
                throw new FormatException("A project must contain 1..128 scenarios.");
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            int nodes = 0;
            foreach (ScenarioDefinition scenario in project.Scenarios)
            {
                if (scenario == null || string.IsNullOrWhiteSpace(scenario.Name) || scenario.Name.Length > 128 || !names.Add(scenario.Name))
                    throw new FormatException("Scenario names must be nonempty, unique and at most 128 characters.");
                ValidateSteps(scenario.Steps, 0, ref nodes, new HashSet<ScenarioStep>());
                if (MinimumActions(scenario.Steps) > MaxExpandedSteps) throw new FormatException("Scenario exceeds the 1,000,000 action budget.");
            }
            if (accounts == null) return;
            if (accounts.Count < 1 || accounts.Count > MaxAccounts) throw new FormatException("Select 1..10,000 existing accounts.");
            HashSet<long> ids = new HashSet<long>();
            for (int i = 0; i < accounts.Count; i++)
            {
                ScenarioAccount account = accounts[i];
                if (account == null || account.PlayerId <= 0 || !ids.Add(account.PlayerId))
                    throw new FormatException("Account player IDs must be positive and unique.");
                if (string.IsNullOrWhiteSpace(account.Token) || account.Token.Length > 4096)
                    throw new FormatException("Every account requires a nonempty token of at most 4096 characters.");
                if (!names.Contains(account.ScenarioName ?? string.Empty)) throw new FormatException("Unknown scenario assignment for player " + account.PlayerId + ".");
                ValidateAccountFields(project.Scenarios.First(s => s.Name == account.ScenarioName).Steps, account.PlayerId, i, 1);
            }
        }

        public static List<ScenarioAccount> ImportAccounts(string csv, string defaultScenarioName)
        {
            if (csv == null) throw new ArgumentNullException("csv");
            if (csv.Length > MaxJsonCharacters) throw new FormatException("Account CSV exceeds 8 MiB characters.");
            List<List<string>> rows = CsvRows(csv.TrimStart('\uFEFF'));
            List<ScenarioAccount> result = new List<ScenarioAccount>();
            HashSet<long> ids = new HashSet<long>();
            bool first = true;
            foreach (List<string> row in rows)
            {
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                if (first && row.Count >= 2 && row[0].Trim().Equals("playerId", StringComparison.OrdinalIgnoreCase))
                {
                    if (!row[1].Trim().Equals("token", StringComparison.OrdinalIgnoreCase)
                        || row.Count > 3 || (row.Count == 3 && !row[2].Trim().Equals("scenario", StringComparison.OrdinalIgnoreCase)))
                        throw new FormatException("CSV header must be playerId,token[,scenario].");
                    first = false; continue;
                }
                first = false;
                if (row.Count < 2 || row.Count > 3) throw new FormatException("Each account row needs playerId,token[,scenario].");
                long id;
                if (!long.TryParse(row[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) || id <= 0 || !ids.Add(id))
                    throw new FormatException("Account player IDs must be positive and unique.");
                string scenario = row.Count == 3 && !string.IsNullOrWhiteSpace(row[2]) ? row[2].Trim() : defaultScenarioName;
                if (string.IsNullOrWhiteSpace(row[1]) || row[1].Length > 4096) throw new FormatException("Account tokens cannot be empty.");
                if (string.IsNullOrWhiteSpace(scenario)) throw new FormatException("Each account needs a scenario assignment.");
                result.Add(new ScenarioAccount { PlayerId = id, Token = row[1], ScenarioName = scenario });
                if (result.Count > MaxAccounts) throw new FormatException("At most 10,000 account rows are supported.");
            }
            if (result.Count == 0) throw new FormatException("Account CSV is empty.");
            return result;
        }

        public static byte[] EncodePayload(ScenarioStep step, long playerId, int userIndex, int iteration)
        {
            if (step == null || step.Fields == null) throw new FormatException("Message fields are required.");
            List<MessageField> fields = new List<MessageField>();
            foreach (MessageField field in step.Fields)
            {
                if (field == null || !Enum.IsDefined(typeof(FieldType), field.Type)) throw new FormatException("Unknown message field type.");
                string value = Substitute(field.TextValue ?? string.Empty, playerId, userIndex, iteration);
                ValidateField(field.Type, value);
                fields.Add(new MessageField(field.Name, field.Type, value));
            }
            byte[] payload = new MessageTemplate(step.MessageId, step.Name, step.Version, fields).EncodePayload();
            if (payload.Length > MaxPayloadBytes) throw new FormatException("Scenario payload plus encryption tag exceeds 1 MiB.");
            return payload;
        }

        internal static long MinimumActions(IList<ScenarioStep> steps)
        {
            long total = 0;
            foreach (ScenarioStep step in steps)
            {
                long value = step.Kind == ScenarioStepKind.Loop ? 1L + Math.Min(MaxExpandedSteps + 1L,
                    (step.DurationMs > 0 ? 1L : step.RepeatCount) * MinimumActions(step.Children)) : 1L;
                total = Math.Min(MaxExpandedSteps + 1L, total + value);
            }
            return total;
        }

        private static void ValidateSteps(IList<ScenarioStep> steps, int depth, ref int nodes, HashSet<ScenarioStep> path)
        {
            if (steps == null || steps.Count == 0) throw new FormatException("Scenarios and loops cannot be empty.");
            if (depth > MaxDepth) throw new FormatException("Loops can nest at most eight levels.");
            foreach (ScenarioStep step in steps)
            {
                if (step == null || !path.Add(step)) throw new FormatException("Null steps and cyclic loop graphs are invalid.");
                if (++nodes > MaxNodes) throw new FormatException("Project exceeds 4,096 steps.");
                if (string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 128) throw new FormatException("Step names require 1..128 characters.");
                if (!Enum.IsDefined(typeof(ScenarioStepKind), step.Kind)) throw new FormatException("Unknown step kind.");
                if (step.Children == null || step.Fields == null) throw new FormatException("Step child/field lists cannot be null.");
                if (step.Kind != ScenarioStepKind.Loop && step.Children.Count != 0) throw new FormatException("Only loops can contain child steps.");
                if (step.Kind == ScenarioStepKind.Loop)
                {
                    if (step.DurationMs < 0 || step.DurationMs > 86400000 || step.RepeatCount < 0 || step.RepeatCount > MaxExpandedSteps
                        || (step.DurationMs == 0 && step.RepeatCount < 1)) throw new FormatException("Loops require a positive repeat count or a duration up to 24 hours.");
                    ValidateSteps(step.Children, depth + 1, ref nodes, path);
                }
                else if (step.Kind == ScenarioStepKind.Delay)
                {
                    if (step.DelayMs < 0 || step.DelayMs > 3600000) throw new FormatException("Delays must be between 0 and 3,600,000 ms.");
                }
                else
                {
                    if (step.MessageId < 1 || step.MessageId > ushort.MaxValue || step.Version < 0 || step.Version > ushort.MaxValue)
                        throw new FormatException("Message IDs require 1..65535 and versions 0..65535.");
                    if (step.MessageId == MessageIds.Authentication || step.MessageId == MessageIds.SessionRequest)
                        throw new FormatException("10100/10101 are session setup; they cannot be scenario Send blocks.");
                    if (step.ExpectedReplyId < 0 || step.ExpectedReplyId > ushort.MaxValue || step.TimeoutMs < 1 || step.TimeoutMs > 600000)
                        throw new FormatException("Reply IDs require 0..65535 and timeouts 1..600000 ms.");
                    if (step.Fields.Count > 256) throw new FormatException("A message can contain at most 256 fields.");
                    foreach (MessageField field in step.Fields)
                        if (field == null || string.IsNullOrWhiteSpace(field.Name) || field.Name.Length > 128
                            || (field.TextValue ?? string.Empty).Length > 262144)
                            throw new FormatException("Fields need names of 1..128 characters and values up to 262144 characters.");
                    EncodePayload(step, 1, 0, 1);
                }
                path.Remove(step);
            }
        }

        private static void ValidateAccountFields(IList<ScenarioStep> steps, long id, int userIndex, int iterationLimit)
        {
            foreach (ScenarioStep step in steps)
            {
                if (step.Kind == ScenarioStepKind.Loop)
                    ValidateAccountFields(step.Children, id, userIndex, step.DurationMs > 0 ? MaxExpandedSteps : step.RepeatCount);
                else if (step.Kind == ScenarioStepKind.Send && step.Fields.Any(f => (f.TextValue ?? string.Empty).Contains("${")))
                {
                    EncodePayload(step, id, userIndex, 1);
                    EncodePayload(step, id, userIndex, Math.Max(1, iterationLimit));
                }
            }
        }

        private static void ValidateField(FieldType type, string value)
        {
            switch (type)
            {
                case FieldType.Int32: case FieldType.VInt: Bounds(value, int.MinValue, int.MaxValue); break;
                case FieldType.Int64: MessageField.ParseLong(value); break;
                case FieldType.UInt24: Bounds(value, 0, 0xFFFFFF); break;
                case FieldType.UInt16: Bounds(value, 0, ushort.MaxValue); break;
                case FieldType.RawByte: Bounds(value, 0, byte.MaxValue); break;
                case FieldType.Bool: MessageField.ParseBool(value); break;
                case FieldType.ByteArrayHex: MessageField.ParseHex(value); break;
                case FieldType.Commands:
                    int count = 0;
                    foreach (string raw in value.Replace("\r\n", "\n").Split('\n'))
                    {
                        string line = raw.Trim(); if (line.Length == 0) continue;
                        int comma = line.IndexOf(',');
                        Bounds(comma < 0 ? line : line.Substring(0, comma), 1, int.MaxValue);
                        MessageField.ParseHex(comma < 0 ? string.Empty : line.Substring(comma + 1));
                        if (++count > 400) throw new FormatException("A command turn can contain at most 400 commands.");
                    }
                    break;
            }
        }

        private static void Bounds(string value, long min, long max)
        {
            long number = MessageField.ParseLong(value);
            if (number < min || number > max) throw new FormatException("Numeric field is outside its encoded type's range.");
        }

        private static string Substitute(string text, long playerId, int userIndex, int iteration)
        {
            StringBuilder result = new StringBuilder(); int offset = 0;
            while (true)
            {
                int start = text.IndexOf("${", offset, StringComparison.Ordinal);
                if (start < 0) { result.Append(text, offset, text.Length - offset); return result.ToString(); }
                result.Append(text, offset, start - offset);
                int end = text.IndexOf('}', start + 2);
                if (end < 0) throw new FormatException("Unterminated scenario variable.");
                string key = text.Substring(start + 2, end - start - 2);
                long value;
                switch (key)
                {
                    case "playerId": value = playerId; break;
                    case "userIndex": value = (long)userIndex + 1; break;
                    case "iteration": value = iteration; break;
                    default: throw new FormatException("Unknown scenario variable ${" + key + "}.");
                }
                result.Append(value.ToString(CultureInfo.InvariantCulture)); offset = end + 1;
            }
        }

        private static object StepObject(ScenarioStep s)
        {
            return new Dictionary<string, object> { { "name", s.Name }, { "kind", s.Kind.ToString() }, { "messageId", s.MessageId },
                { "version", s.Version }, { "fields", s.Fields.Select(f => (object)new Dictionary<string, object> {
                    { "name", f.Name }, { "type", f.Type.ToString() }, { "textValue", f.TextValue }
                }).ToList() }, { "expectedReplyId", s.ExpectedReplyId }, { "timeoutMs", s.TimeoutMs }, { "delayMs", s.DelayMs },
                { "repeatCount", s.RepeatCount }, { "durationMs", s.DurationMs }, { "children", s.Children.Select(StepObject).ToList() } };
        }

        private static List<ScenarioStep> ReadSteps(List<object> raw, int depth, ref int nodes)
        {
            if (raw.Count == 0) return new List<ScenarioStep>();
            if (depth > MaxDepth) throw new FormatException("Loops can nest at most eight levels.");
            List<ScenarioStep> steps = new List<ScenarioStep>();
            foreach (object entry in raw)
            {
                if (++nodes > MaxNodes) throw new FormatException("Project exceeds 4,096 steps.");
                Dictionary<string, object> item = Object(entry);
                ScenarioStepKind kind;
                if (!Enum.TryParse(Text(item, "kind", "Send"), true, out kind) || !Enum.IsDefined(typeof(ScenarioStepKind), kind))
                    throw new FormatException("Unknown scenario step kind.");
                ScenarioStep step = new ScenarioStep { Name = Text(item, "name", "Step"), Kind = kind,
                    MessageId = Integer(item, "messageId", 0), Version = Integer(item, "version", 1),
                    ExpectedReplyId = Integer(item, "expectedReplyId", 0), TimeoutMs = Integer(item, "timeoutMs", 3000),
                    DelayMs = Integer(item, "delayMs", 0), RepeatCount = Integer(item, "repeatCount", 1), DurationMs = Integer(item, "durationMs", 0) };
                foreach (object rawField in Array(item, "fields", true))
                {
                    Dictionary<string, object> field = Object(rawField); FieldType type;
                    if (!Enum.TryParse(Text(field, "type", "String"), true, out type) || !Enum.IsDefined(typeof(FieldType), type))
                        throw new FormatException("Unknown field type.");
                    step.Fields.Add(new MessageField(Text(field, "name", "Field"), type, Text(field, "textValue", string.Empty)));
                }
                step.Children = ReadSteps(Array(item, "children", true), depth + 1, ref nodes);
                steps.Add(step);
            }
            return steps;
        }

        private static Dictionary<string, object> Object(object raw)
        { return raw as Dictionary<string, object> ?? throw new FormatException("Expected a scenario JSON object."); }
        private static object Get(Dictionary<string, object> item, string name)
        {
            foreach (KeyValuePair<string, object> pair in item)
                if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            return null;
        }
        private static List<object> Array(Dictionary<string, object> item, string name, bool optional = false)
        {
            object value = Get(item, name);
            if (value == null && optional) return new List<object>();
            return value as List<object> ?? throw new FormatException("Expected array '" + name + "'.");
        }
        private static string Text(Dictionary<string, object> item, string name, string fallback)
        {
            object value = Get(item, name);
            if (value == null) return fallback;
            return value as string ?? throw new FormatException("Expected string '" + name + "'.");
        }
        private static int Integer(Dictionary<string, object> item, string name, int fallback)
        {
            object value = Get(item, name); if (value == null) return fallback;
            if (!(value is long) || (long)value < int.MinValue || (long)value > int.MaxValue)
                throw new FormatException("Expected bounded integer '" + name + "'.");
            return (int)(long)value;
        }

        private static void PreflightJson(string json)
        {
            if (json == null) throw new ArgumentNullException("json");
            if (json.Length > MaxJsonCharacters) throw new FormatException("Scenario JSON exceeds 8 MiB characters.");
            int depth = 0; bool quoted = false, escaped = false;
            foreach (char c in json)
            {
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == '{' || c == '[') { if (++depth > 64) throw new FormatException("Scenario JSON nesting exceeds 64 levels."); }
                else if (c == '}' || c == ']') { if (--depth < 0) throw new FormatException("Unbalanced JSON containers."); }
            }
            if (quoted || depth != 0) throw new FormatException("Incomplete scenario JSON.");
        }

        private static List<List<string>> CsvRows(string text)
        {
            List<List<string>> rows = new List<List<string>>(); List<string> row = new List<string>();
            StringBuilder field = new StringBuilder(); bool quoted = false, closedQuote = false;
            for (int i = 0; i <= text.Length; i++)
            {
                char c = i == text.Length ? '\n' : text[i];
                if (quoted)
                {
                    if (i == text.Length) throw new FormatException("Unterminated CSV quote.");
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else { quoted = false; closedQuote = true; }
                    }
                    else field.Append(c);
                }
                else if (c == ',' || c == '\r' || c == '\n')
                {
                    row.Add(field.ToString()); field.Clear(); closedQuote = false;
                    if (c != ',')
                    {
                        rows.Add(row); row = new List<string>();
                        if (rows.Count > MaxAccounts + 1) throw new FormatException("Account CSV exceeds the row budget.");
                        if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    }
                }
                else if (c == '"' && field.Length == 0 && !closedQuote) quoted = true;
                else
                {
                    if (closedQuote || c == '"') throw new FormatException("Unexpected characters or quote in CSV field.");
                    field.Append(c);
                }
            }
            return rows;
        }
    }
}
