using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Hbs.Core.Game;

namespace Hbs.TestClient
{
    internal interface IUiTick { void UiTick(); }

    public class MainForm : Form
    {
        private const int MaxPendingLines = 2000;
        private readonly ConcurrentQueue<string> _pendingLog = new ConcurrentQueue<string>();
        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(18, 8) };
        private readonly TextBox _log = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Both, WordWrap = false, Tag = "code"
        };
        private readonly Label _connectionSummary = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
        private readonly Label _logSummary = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Tag = "muted" };
        private readonly CheckBox _autoScroll = new CheckBox { Text = "Auto-scroll", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly Button _pause = new Button { Text = "Pause", AutoSize = true, MinimumSize = new Size(76, 30) };
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        private readonly ConnectionPanel _connection;
        private readonly WebApiPanel _webApi;
        private readonly MessageBuilderPanel _builder;
        private readonly StressPanel _stress;
        private readonly HttpLoginLoadPanel _httpLoginLoad;
        private readonly ScenariosPanel _scenarios;
        private int _pendingCount;
        private long _droppedLines;
        private bool _logPaused;
        private bool _logExpanded;
        private RowStyle _logRow;
        private readonly Button _toggleLog = new Button { Text = "Show log", AutoSize = true, MinimumSize = new Size(90, 28) };
        private volatile bool _closing;

        public MainForm()
        {
            Text = "HBS Test Client";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1220, 860);
            MinimumSize = new Size(1000, 660);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            _connection = new ConnectionPanel(LogLine) { Dock = DockStyle.Fill };
            _webApi = new WebApiPanel(LogLine) { Dock = DockStyle.Fill };
            _builder = new MessageBuilderPanel(LogLine, delegate { return _connection.Session; }, _connection) { Dock = DockStyle.Fill };
            _stress = new StressPanel(LogLine) { Dock = DockStyle.Fill };
            _httpLoginLoad = new HttpLoginLoadPanel(LogLine) { Dock = DockStyle.Fill };
            _scenarios = new ScenariosPanel(LogLine) { Dock = DockStyle.Fill };
            _tabs.TabPages.Add(MakeTab("Connection", _connection));
            _tabs.TabPages.Add(MakeTab("WebAPI", _webApi));
            _tabs.TabPages.Add(MakeTab("Builder", _builder));
            _tabs.TabPages.Add(MakeTab("Stress", _stress));
            _tabs.TabPages.Add(MakeTab("HTTP Login Load", _httpLoginLoad));
            _tabs.TabPages.Add(MakeTab("Scenarios", _scenarios));
            _tabs.TabPages.Add(MakeTab("Quirks", new QuirksPanel(LogLine) { Dock = DockStyle.Fill }));
            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1,
                Padding = new Padding(12), Tag = "canvas"
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.Controls.Add(BuildHeader(), 0, 0);
            _logRow = new RowStyle(SizeType.Absolute, 38);
            root.RowStyles.Add(_logRow);
            root.Controls.Add(_tabs, 0, 1);
            root.Controls.Add(BuildLog(), 0, 2);
            Controls.Add(root);
            UiTheme.Apply(this);
            _uiTimer.Tick += delegate
            {
                if (_closing) return;
                _connection.UiTick();
                _webApi.UiTick();
                _builder.UiTick();
                _stress.UiTick();
                _httpLoginLoad.UiTick();
                _scenarios.UiTick();
                GameSession session = _connection.Session;
                bool logged = session != null && session.State == SessionState.Logged;
                _connectionSummary.Text = logged ? session.TransportDescription + "  ·  Player " + session.PlayerId :
                    session == null ? "No active game session" : session.TransportDescription + "  ·  " + session.State;
                _connectionSummary.ForeColor = logged ? UiTheme.Success : UiTheme.Muted;
                DrainLog();
            };
            _uiTimer.Start();
            Shown += delegate { FitWorkingArea(); WindowState = FormWindowState.Maximized; };
            FormClosing += delegate { Shutdown(); };
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.L) { ClearLog(); e.SuppressKeyPress = true; }
            };
            LogLine("Ready. Connect to a game server, use WebAPI, or configure a load test.");
            LogLine("Connection and Builder share one session. Each tab includes a short usage guide.");
        }

        private Control BuildHeader()
        {
            TableLayoutPanel header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Tag = "canvas" };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.Controls.Add(new Label { Text = "HBS  /  Test Client", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 20f, FontStyle.Bold), Tag = "canvas" }, 0, 0);
            header.Controls.Add(new Label { Text = "Game protocol, WebAPI and load testing", AutoSize = true, Tag = "muted", Margin = new Padding(3, 0, 0, 0) }, 0, 1);
            header.Controls.Add(_connectionSummary, 1, 0);
            header.SetRowSpan(_connectionSummary, 2);
            return header;
        }

        private Control BuildLog()
        {
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = new Padding(0) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.Controls.Add(new Label { Text = "Activity log", AutoSize = true, Anchor = AnchorStyles.Left, Tag = "heading" }, 0, 0);
            toolbar.Controls.Add(_logSummary, 1, 0);
            toolbar.Controls.Add(_autoScroll, 2, 0);
            toolbar.Controls.Add(_pause, 3, 0);
            Button copy = new Button { Text = "Copy", AutoSize = true, MinimumSize = new Size(70, 30) };
            Button clear = new Button { Text = "Clear", AutoSize = true, MinimumSize = new Size(70, 30) };
            toolbar.Controls.Add(copy, 4, 0);
            toolbar.Controls.Add(clear, 5, 0);
            toolbar.Controls.Add(_toggleLog, 6, 0);
            _log.Visible = false;
            _toggleLog.Click += delegate
            {
                _logExpanded = !_logExpanded;
                _toggleLog.Text = _logExpanded ? "Hide log" : "Show log";
                _logRow.Height = _logExpanded ? 190 : 38;
                _log.Visible = _logExpanded;
            };
            _pause.Click += delegate { _logPaused = !_logPaused; _pause.Text = _logPaused ? "Resume" : "Pause"; };
            clear.Click += delegate { ClearLog(); };
            copy.Click += delegate
            {
                if (_log.TextLength == 0) return;
                try { Clipboard.SetText(_log.Text); }
                catch (System.Runtime.InteropServices.ExternalException) { LogLine("Clipboard is busy. Try Copy again."); }
            };
            layout.Controls.Add(toolbar, 0, 0);
            layout.Controls.Add(_log, 0, 1);
            return layout;
        }

        private static TabPage MakeTab(string title, Control content)
        {
            TabPage page = new TabPage(title) { Padding = new Padding(8) };
            TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            RowStyle helpRow = new RowStyle(SizeType.Absolute, 0);
            root.RowStyles.Add(helpRow);
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            string helpText = TabHelp(title);
            int sentence = helpText.IndexOf("HOW:", StringComparison.Ordinal);
            string summary = sentence < 0 ? helpText : helpText.Substring(0, sentence);
            toolbar.Controls.Add(new Label { Text = summary.Replace("WHAT: ", ""), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Tag = "muted" }, 0, 0);
            Button help = new Button { Text = "Help", AutoSize = true, Margin = new Padding(0), MinimumSize = new Size(64, 26) };
            toolbar.Controls.Add(help, 1, 0);
            TextBox guide = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, TabStop = false, Text = helpText, Tag = "help", Visible = false, Margin = new Padding(0, 4, 0, 6) };
            help.Click += delegate { guide.Visible = !guide.Visible; helpRow.Height = guide.Visible ? 76 : 0; help.Text = guide.Visible ? "Hide help" : "Help"; };
            root.Controls.Add(toolbar, 0, 0);
            root.Controls.Add(guide, 0, 1);
            root.Controls.Add(content, 0, 2);
            page.Controls.Add(root);
            return page;
        }

        private static string TabHelp(string tab)
        {
            switch (tab)
            {
                case "Connection":
                    return "WHAT: inspect a game session over Direct TCP or TLS. HOW: Choose a transport and server port; Connect opens the transport; Log in performs the 10100 handshake and 10101 authentication. " +
                        "Then send a keepalive or visit home. User ID 0 or an empty token creates a server account. Session details show counters, nonces and the login result.";
                case "WebAPI":
                    return "WHAT: test the HTTP API, normally port 8088. HOW: Register, Log in, then request Players. " +
                        "The 12-login probe checks whether the target enforces a limit. WebAPI login may pair the next game connection from the same IP to that account.";
                case "Builder":
                    return "WHAT: edit protocol templates and inspect the payload. HOW: choose a template, edit fields and review the hex preview. " +
                        "Send uses the Connection session; Raw bypasses game crypto while retaining TCP/TLS. Send + wait observes a common reply for up to three seconds. Read Quirks before sending wire probes.";
                case "Stress":
                    return "WHAT: run game-socket or HTTP load tests. HOW: set target, session count and ramp/concurrency, then start a transport. " +
                        "Fixed game credentials may replace the same player; account creation is opt-in. A silent handshake can indicate overload: inspect server logs. Results include latency; set a CSV path for per-session export.";
                case "HTTP Login Load":
                    return "WHAT: send incremental simultaneous logins directly to a running HTTP server. HOW: enter the base URL, increasing stages and existing credentials, then run. " +
                        "Use CSV for distinct accounts, or one account for repeated requests. Each stage opens its connections before the burst. Results never include passwords or tokens.";
                case "Scenarios":
                    return "WHAT: design reusable message sequences and run them for distinct existing accounts. HOW: edit Send, Delay and nested Loop blocks in Designer; save definitions as JSON. " +
                        "In Run users, import playerId,token,scenario CSV or enter accounts, select Direct TCP/TLS and start enabled users. Each user logs in automatically. Stop selected user or Stop all cancels owned sessions. JSON definitions contain no account list.";
                case "Quirks":
                    return "WHAT: reference for the server behavior this tool was built to probe. HOW: read framing, crypto and account notes before crafting messages or interpreting failures. " +
                        "These notes describe the investigated implementation; compare with the server version you are testing.";
                default: return string.Empty;
            }
        }

        /// <summary>Bounded producer queue; background logs do not post a UI callback per line.</summary>
        public void LogLine(string line)
        {
            if (_closing || string.IsNullOrEmpty(line)) return;
            if (Interlocked.Increment(ref _pendingCount) > MaxPendingLines)
            {
                Interlocked.Decrement(ref _pendingCount);
                Interlocked.Increment(ref _droppedLines);
                return;
            }
            if (line.Length > 12000) line = line.Substring(0, 12000) + " … [truncated]";
            _pendingLog.Enqueue("[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + line);
        }

        private void DrainLog()
        {
            _logSummary.Text = (_logPaused ? "Paused  ·  " : string.Empty) + Volatile.Read(ref _pendingCount) +
                " queued  ·  " + Interlocked.Read(ref _droppedLines) + " dropped";
            if (_logPaused) return;
            StringBuilder batch = new StringBuilder();
            string line;
            for (int i = 0; i < 100 && batch.Length < 24000 && _pendingLog.TryDequeue(out line); i++)
            {
                Interlocked.Decrement(ref _pendingCount);
                batch.AppendLine(line);
            }
            if (batch.Length == 0) return;
            int selection = _log.SelectionStart;
            int length = _log.SelectionLength;
            bool preserveViewport = !_autoScroll.Checked && Environment.OSVersion.Platform == PlatformID.Win32NT;
            int firstLine = preserveViewport ? SendMessage(_log.Handle, 0x00ce, IntPtr.Zero, IntPtr.Zero).ToInt32() : 0;
            if (_log.TextLength > 180000)
            {
                int trim = _log.TextLength - 100000;
                if (preserveViewport) firstLine = Math.Max(0, firstLine - _log.GetLineFromCharIndex(trim));
                _log.Select(0, trim);
                _log.SelectedText = string.Empty;
                selection = Math.Max(0, selection - trim);
            }
            _log.AppendText(batch.ToString());
            _log.Select(_autoScroll.Checked ? _log.TextLength : selection,
                _autoScroll.Checked ? 0 : Math.Min(length, _log.TextLength - selection));
            if (_autoScroll.Checked) _log.ScrollToCaret();
            else if (preserveViewport)
            {
                int current = SendMessage(_log.Handle, 0x00ce, IntPtr.Zero, IntPtr.Zero).ToInt32();
                SendMessage(_log.Handle, 0x00b6, IntPtr.Zero, new IntPtr(firstLine - current));
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        private void ClearLog()
        {
            string ignored;
            while (_pendingLog.TryDequeue(out ignored)) Interlocked.Decrement(ref _pendingCount);
            Interlocked.Exchange(ref _droppedLines, 0);
            _log.Clear();
        }

        private void FitWorkingArea()
        {
            Rectangle area = Screen.FromControl(this).WorkingArea;
            Size available = new Size(Math.Max(1, area.Width - 24), Math.Max(1, area.Height - 24));
            MinimumSize = new Size(Math.Min(MinimumSize.Width, available.Width), Math.Min(MinimumSize.Height, available.Height));
            Size = new Size(Math.Min(Width, available.Width), Math.Min(Height, available.Height));
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        }

        private void Shutdown()
        {
            if (_closing) return;
            _closing = true;
            _uiTimer.Stop();
            _connection.Shutdown();
            _stress.Shutdown();
            _httpLoginLoad.Shutdown();
            _scenarios.Shutdown();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shutdown(); _uiTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
