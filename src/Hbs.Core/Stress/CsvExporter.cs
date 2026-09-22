using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Hbs.Core.Stress
{
    /// <summary>Writes stress session records as CSV (well-formed: quoting + RFC 4180 CRLF).</summary>
    public static class CsvExporter
    {
        public static void WriteSessions(string path, IEnumerable<SessionRecord> records)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("index,kind,outcome,connect_ms,request_ms,total_ms,bytes_in,bytes_out,status,detail\r\n");
            foreach (SessionRecord r in records)
            {
                sb.Append(r.Index.ToString(CultureInfo.InvariantCulture)).Append(',');
                sb.Append(Escape(r.Kind)).Append(',');
                sb.Append(Escape(r.Outcome)).Append(',');
                sb.Append(r.ConnectMs.ToString("0.###", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(r.RequestMs.ToString("0.###", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(r.TotalMs.ToString("0.###", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(r.BytesIn.ToString(CultureInfo.InvariantCulture)).Append(',');
                sb.Append(r.BytesOut.ToString(CultureInfo.InvariantCulture)).Append(',');
                sb.Append(r.Status.ToString(CultureInfo.InvariantCulture)).Append(',');
                sb.Append(Escape(r.Detail));
                sb.Append("\r\n");
            }
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static string Escape(string value)
        {
            if (value == null)
            {
                return "";
            }
            bool needsQuotes = value.IndexOf(',') >= 0 || value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0;
            if (!needsQuotes)
            {
                return value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
