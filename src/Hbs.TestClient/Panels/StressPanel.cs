using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Stress;

namespace Hbs.TestClient
{
    /// <summary>Configures the existing stress engines and presents their completed-run results.</summary>
    public class StressPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 18000 };
        private readonly TabControl _modes = new TabControl { Dock = DockStyle.Fill };
        private readonly Label[] _metricCaptions = new Label[4];
        private readonly Label[] _metricValues = new Label[4];
        private readonly Label _resultTitle = new Label { Text = "Game results", AutoSize = true, Tag = "heading" };
        private readonly Label _resultDetail = new Label { AutoSize = true, Dock = DockStyle.Fill, Tag = "muted" };
        private TextBox _host, _port, _sessions, _ramp, _concurrency, _hold, _ka, _user, _token, _gameCsv;
        private ComboBox _mode, _gameTransport;
        private readonly TlsUiSettings _tlsSettings = new TlsUiSettings();
        private Button _tlsButton;
        private Label _tlsSummary;
        private string _gameTransportName = "Direct TCP";
        private CheckBox _createAccounts, _oversized, _coalesced;
        private TextBox _url, _requests, _workers, _webUser, _webPass, _webCsv;
        private ComboBox _endpoint;
        private CheckBox _pace;
        private Button _gameRun, _gameCancel, _webRun, _webCancel;
        private Label _gameStatus, _webStatus, _gameError, _webError;
        private Control _gameSettings, _webSettings;
        private TextBox _output;
        private CancellationTokenSource _gameCancellation, _webCancellation;
        private Stopwatch _gameClock, _webClock;
        private StressSummary _gameSummary, _webSummary;
        private string _gameReport, _webReport;
        private string _gameState = "Ready", _webState = "Ready";
        private string _gameP95 = "—", _webP95 = "—";
        private bool _gameRunning, _webRunning, _gameStopping, _webStopping;
        private volatile bool _shutdown;

        public StressPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;
            AutoScroll = false;
            Padding = new Padding(0);
            Tag = "canvas";
            SplitContainer split = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Vertical,
                Size = new Size(1140, 650), Panel1MinSize = 440, Panel2MinSize = 320,
                SplitterDistance = 590, SplitterWidth = 7, FixedPanel = FixedPanel.Panel1
            };
            _modes.TabPages.Add(BuildGamePage());
            _modes.TabPages.Add(BuildWebPage());
            _modes.SelectedIndexChanged += delegate { RefreshResults(); };
            split.Panel1.Controls.Add(_modes);
            split.Panel2.Controls.Add(BuildResults());
            Controls.Add(split);
            UiTheme.Apply(this);
            UpdateModeFields();
            UpdateAccountFields();
            UpdateWebFields();
            UpdateTransportFields();
            RefreshResults();
            UiTick();
        }

        private TabPage BuildGamePage()
        {
            TableLayoutPanel settings = Stack();
            TableLayoutPanel target = Grid(3);
            _host = AddField(target, "Host", "127.0.0.1", 0, 0);
            _port = AddField(target, "Server port", "9339", 1, 0);
            _gameTransport = AddChoice(target, "Transport", 2, 0, "Direct TCP", "TLS");
            _mode = AddChoice(target, "Session mode", 0, 1, "login", "hold", "keepalive");
            _hold = AddField(target, "Hold seconds", "10", 1, 1, "Used by hold and keepalive modes.");
            _ka = AddField(target, "Keepalive ms", "3000", 2, 1);
            TableLayoutPanel tls = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
            tls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _tlsButton = MakeButton("TLS settings…", delegate { TlsSettingsDialog.Edit(this, _tlsSettings); UpdateTransportFields(); });
            _tlsSummary = new Label { Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted", Padding = new Padding(0, 5, 0, 0) };
            tls.Controls.Add(_tlsButton, 0, 0); tls.Controls.Add(_tlsSummary, 1, 0);
            target.Controls.Add(tls, 0, 2); target.SetColumnSpan(tls, 3);
            _gameTransport.SelectedIndexChanged += delegate
            {
                if (_gameTransport.SelectedIndex == 1 && _port.Text.Trim() == "9339") _port.Text = "19339";
                else if (_gameTransport.SelectedIndex == 0 && _port.Text.Trim() == "19339") _port.Text = "9339";
                UpdateTransportFields();
            };
            settings.Controls.Add(Group("Target and session", target));
            TableLayoutPanel load = Grid(3);
            _sessions = AddField(load, "Total sessions", "50", 0, 0);
            _ramp = AddField(load, "Ramp / second", "25", 1, 0, "Use 0 to start all sessions at once.");
            _concurrency = AddField(load, "Concurrent sessions", "50", 2, 0, "The engine's semaphore covers the full session, including its hold period.");
            settings.Controls.Add(Group("Load profile", load));
            _mode.SelectedIndexChanged += delegate { UpdateModeFields(); };
            TableLayoutPanel account = Stack();
            TableLayoutPanel credentials = Grid(2);
            _user = AddField(credentials, "Existing player ID", "100000", 0, 0);
            _token = AddField(credentials, "Game token", "hbs-stress", 1, 0);
            _token.UseSystemPasswordChar = true;
            _createAccounts = Check("Create a real account for each session");
            _tips.SetToolTip(_createAccounts, "Opt-in: sends a non-positive player ID and creates permanent server accounts.");
            _createAccounts.CheckedChanged += delegate { UpdateAccountFields(); };
            account.Controls.Add(credentials);
            account.Controls.Add(_createAccounts);
            settings.Controls.Add(Group("Accounts", account));
            TableLayoutPanel probes = Stack();
            _oversized = Check("Send an oversized keepalive payload (2,100 bytes)");
            _coalesced = Check("Send two keepalive frames in one write");
            probes.Controls.Add(_oversized);
            probes.Controls.Add(_coalesced);
            settings.Controls.Add(Group("Optional wire probes", probes));
            settings.Controls.Add(Group("Export", CsvField(out _gameCsv)));
            _gameSettings = settings;
            _gameRun = MakeButton("Run game test", delegate { RunGame(); }, "primary");
            _gameCancel = MakeButton("Stop game test", delegate { StopRun(true); }, "danger");
            return Page("Game socket", settings, _gameRun, _gameCancel, out _gameStatus, out _gameError);
        }

        private TabPage BuildWebPage()
        {
            TableLayoutPanel settings = Stack();
            TableLayoutPanel target = Grid(2);
            _url = AddField(target, "Base URL", "http://127.0.0.1:8088", 0, 0);
            _endpoint = AddChoice(target, "Endpoint", 1, 0, "login", "register", "players", "player", "alliances");
            settings.Controls.Add(Group("Target", target));
            TableLayoutPanel load = Grid(2);
            _requests = AddField(load, "Total requests", "50", 0, 0);
            _workers = AddField(load, "Concurrent workers", "8", 1, 0);
            settings.Controls.Add(Group("Load profile", load));
            TableLayoutPanel account = Grid(2);
            _webUser = AddField(account, "Existing username", "tester", 0, 0, "Used by login. Leave empty to exercise generated usernames instead.");
            _webPass = AddField(account, "Password", "testpass", 1, 0);
            _webPass.UseSystemPasswordChar = true;
            settings.Controls.Add(Group("Login credentials", account));
            _endpoint.SelectedIndexChanged += delegate { UpdateWebFields(); };
            TableLayoutPanel pacing = Stack();
            _pace = Check("Space requests about 6.4 seconds apart (rate-limit pacing)");
            pacing.Controls.Add(_pace);
            settings.Controls.Add(Group("Pacing", pacing));
            settings.Controls.Add(Group("Export", CsvField(out _webCsv)));
            _webSettings = settings;
            _webRun = MakeButton("Run web test", delegate { RunWeb(); }, "primary");
            _webCancel = MakeButton("Stop web test", delegate { StopRun(false); }, "danger");
            return Page("WebAPI", settings, _webRun, _webCancel, out _webStatus, out _webError);
        }

        private static TabPage Page(string title, Control settings, Button run, Button stop, out Label status, out Label error)
        {
            TabPage page = new TabPage(title) { Padding = new Padding(8) };
            TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0, 0, 0, 6) };
            settings.Dock = DockStyle.Top;
            scroll.Controls.Add(settings);
            error = new Label { AutoSize = true, Dock = DockStyle.Fill, ForeColor = UiTheme.Danger, Margin = new Padding(4, 2, 4, 4) };
            TableLayoutPanel actions = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.Controls.Add(run, 0, 0);
            actions.Controls.Add(stop, 1, 0);
            status = new Label { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
            actions.Controls.Add(status, 2, 0);
            root.Controls.Add(scroll, 0, 0);
            root.Controls.Add(error, 0, 1);
            root.Controls.Add(actions, 0, 2);
            page.Controls.Add(root);
            return page;
        }

        private Control BuildResults()
        {
            TableLayoutPanel result = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0, 5, 0, 0) };
            result.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            result.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            result.Controls.Add(_resultTitle, 0, 0);
            TableLayoutPanel metrics = Grid(2);
            string[] names = { "Attempted", "Succeeded", "Failures", "Latency p95" };
            for (int i = 0; i < names.Length; i++)
            {
                TableLayoutPanel card = Stack();
                card.Margin = new Padding(0, 5, 8, 5);
                _metricCaptions[i] = new Label { Text = names[i], AutoSize = true, Tag = "muted" };
                card.Controls.Add(_metricCaptions[i]);
                _metricValues[i] = new Label { Text = "—", AutoSize = true, Tag = "heading" };
                card.Controls.Add(_metricValues[i]);
                metrics.Controls.Add(card, i % 2, i / 2);
            }
            result.Controls.Add(metrics, 0, 1);
            _resultDetail.Margin = new Padding(3, 0, 3, 5);
            result.Controls.Add(_resultDetail, 0, 2);
            _output = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Both, WordWrap = false, Tag = "code"
            };
            result.Controls.Add(_output, 0, 3);
            return result;
        }

        public void Shutdown()
        {
            _shutdown = true;
            Cancel(_gameCancellation);
            Cancel(_webCancellation);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shutdown(); _tips.Dispose(); }
            base.Dispose(disposing);
        }

        public void UiTick()
        {
            if (_shutdown || IsDisposed) return;
            RefreshState(true);
            RefreshState(false);
        }

        private void RefreshState(bool game)
        {
            bool running = game ? _gameRunning : _webRunning;
            bool stopping = game ? _gameStopping : _webStopping;
            Label status = game ? _gameStatus : _webStatus;
            Stopwatch clock = game ? _gameClock : _webClock;
            string state = game ? _gameState : _webState;
            status.Text = state + (clock == null ? "" : " · " + clock.Elapsed.ToString(@"hh\:mm\:ss"));
            status.ForeColor = running ? UiTheme.Accent : state == "Failed" ? UiTheme.Danger : UiTheme.Muted;
            (game ? _gameRun : _webRun).Enabled = !running;
            (game ? _gameCancel : _webCancel).Enabled = running && !stopping;
            (game ? _gameCancel : _webCancel).Text = stopping ? "Stopping…" : game ? "Stop game test" : "Stop web test";
            (game ? _gameSettings : _webSettings).Enabled = !running;
            (game ? _gameError : _webError).ForeColor = UiTheme.Danger;
        }

        private void RunGame()
        {
            if (_gameRunning || _shutdown) return;
            try
            {
                string host = _host.Text.Trim();
                if (host.Length == 0) throw new ArgumentException("Enter the game server host.");
                GameStressOptions o = GameStressOptions.CreateDefault(host, Number(_port, "Server port", 1, 65535));
                o.UseTls = _gameTransport.SelectedIndex == 1;
                o.TlsServerName = o.UseTls ? _tlsSettings.ServerName : null;
                o.TlsCertificateSha256 = o.UseTls ? _tlsSettings.CertificateSha256 : null;
                _gameTransportName = o.UseTls ? "TLS" : "Direct TCP";
                o.Sessions = Number(_sessions, "Total sessions", 1);
                o.RampPerSecond = Number(_ramp, "New sessions per second", 0);
                o.MaxConcurrent = Number(_concurrency, "Concurrent sessions", 1);
                o.Mode = _mode.SelectedIndex == 1 ? GameStressMode.HoldOpen : _mode.SelectedIndex == 2 ? GameStressMode.KeepAliveLoop : GameStressMode.LoginOnly;
                o.HoldSeconds = o.Mode == GameStressMode.LoginOnly ? 0 : Number(_hold, "Hold duration", 0);
                o.KeepAliveIntervalMs = o.Mode == GameStressMode.KeepAliveLoop ? Number(_ka, "Keepalive interval", 1) : 3000;
                o.CreateAccountPerSession = _createAccounts.Checked;
                if (!o.CreateAccountPerSession)
                {
                    long id;
                    if (!long.TryParse(_user.Text.Trim(), out id) || id <= 0) throw new ArgumentException("Enter a positive existing player ID, or select account creation.");
                    if (string.IsNullOrWhiteSpace(_token.Text)) throw new ArgumentException("Enter the existing account's game token, or select account creation.");
                    o.UserId = id;
                    o.UserToken = _token.Text;
                }
                o.OversizedProbe = _oversized.Checked;
                o.CoalescedProbe = _coalesced.Checked;
                o.CsvPath = NullIfEmpty(_gameCsv.Text);
                _gameError.Text = "";
                StartRun(true, delegate(CancellationToken ct) { return GameStress.RunAsync(o, line => Log("[stress] " + line), ct); });
            }
            catch (ArgumentException ex) { _gameError.Text = ex.Message; }
        }

        private void RunWeb()
        {
            if (_webRunning || _shutdown) return;
            try
            {
                Uri uri;
                if (!Uri.TryCreate(_url.Text.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
                    throw new ArgumentException("Enter an absolute HTTP or HTTPS base URL.");
                WebStressOptions o = WebStressOptions.CreateDefault(_url.Text.Trim());
                o.Requests = Number(_requests, "Total requests", 1);
                o.Workers = Number(_workers, "Concurrent workers", 1);
                o.Endpoint = (WebStressEndpoint)_endpoint.SelectedIndex;
                o.ExistingUsername = NullIfEmpty(_webUser.Text);
                o.ExistingPassword = NullIfEmpty(_webPass.Text);
                o.PaceUnderRateLimit = _pace.Checked;
                o.CsvPath = NullIfEmpty(_webCsv.Text);
                _webError.Text = "";
                StartRun(false, delegate(CancellationToken ct) { return WebStress.RunAsync(o, line => Log("[webstress] " + line), ct); });
            }
            catch (ArgumentException ex) { _webError.Text = ex.Message; }
        }

        private void StartRun(bool game, Func<CancellationToken, Task<StressSummary>> run)
        {
            CancellationTokenSource cancellation = new CancellationTokenSource();
            if (game)
            {
                _gameCancellation = cancellation; _gameRunning = true; _gameStopping = false;
                _gameState = "Running"; _gameClock = Stopwatch.StartNew();
                _gameSummary = null; _gameReport = null; _gameP95 = "—";
            }
            else
            {
                _webCancellation = cancellation; _webRunning = true; _webStopping = false;
                _webState = "Running"; _webClock = Stopwatch.StartNew();
                _webSummary = null; _webReport = null; _webP95 = "—";
            }
            UiTick();
            RefreshResults();
            Task.Run(async delegate
            {
                StressSummary summary = null;
                string error = null;
                try { summary = await run(cancellation.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                bool stopped = cancellation.IsCancellationRequested;
                cancellation.Dispose();
                Post(delegate { CompleteRun(game, summary, stopped, error); });
            });
        }

        private void CompleteRun(bool game, StressSummary summary, bool stopped, string error)
        {
            string state = error != null ? "Failed" : stopped ? "Stopped" : "Completed";
            string report = error != null ? "Run failed: " + error : summary == null ? "Run stopped before results were returned." : summary.ToString().Replace("\n", "\r\n");
            LatencyStats latency = summary == null ? null : summary.Counters.Latencies();
            string p95 = latency == null || latency.Count == 0 ? "—" : latency.P95.ToString("0") + " ms";
            if (game)
            {
                _gameRunning = false; _gameStopping = false; _gameCancellation = null; _gameClock.Stop();
                _gameState = state; _gameSummary = summary; _gameReport = report; _gameP95 = p95;
            }
            else
            {
                _webRunning = false; _webStopping = false; _webCancellation = null; _webClock.Stop();
                _webState = state; _webSummary = summary; _webReport = report; _webP95 = p95;
            }
            UiTick();
            RefreshResults();
        }

        private void StopRun(bool game)
        {
            if (!(game ? _gameRunning : _webRunning)) return;
            if (game) { _gameStopping = true; _gameState = "Stopping"; }
            else { _webStopping = true; _webState = "Stopping"; }
            Cancel(game ? _gameCancellation : _webCancellation);
            UiTick();
            RefreshResults();
        }

        private static void Cancel(CancellationTokenSource cancellation)
        {
            if (cancellation == null) return;
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private void Post(Action action)
        {
            if (_shutdown || IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate { if (!_shutdown && !IsDisposed && !Disposing) action(); });
            }
            catch (InvalidOperationException) { }
        }

        private void Log(string line)
        {
            // MainForm owns the bounded, thread-safe log queue. Do not enqueue
            // one BeginInvoke per engine line ahead of that queue.
            if (!_shutdown) _log(line);
        }

        private void RefreshResults()
        {
            bool game = _modes.SelectedIndex == 0;
            StressSummary summary = game ? _gameSummary : _webSummary;
            string report = game ? _gameReport : _webReport;
            bool running = game ? _gameRunning : _webRunning;
            bool stopping = game ? _gameStopping : _webStopping;
            _resultTitle.Text = (game ? "Game / " + _gameTransportName : "WebAPI") + " results · " + (game ? _gameState : _webState);
            _metricCaptions[1].Text = game ? "Logged in" : "HTTP success";
            _metricCaptions[2].Text = "Failure events";
            _metricCaptions[3].Text = game ? "Login latency p95" : "Request latency p95";
            _metricValues[0].Text = summary == null ? "—" : summary.Counters.Attempted.ToString("N0");
            _metricValues[1].Text = summary == null ? "—" : (game ? summary.Counters.LoggedIn : summary.Counters.Succeeded).ToString("N0");
            _metricValues[2].Text = summary == null ? "—" : summary.Counters.Failed.ToString("N0");
            _metricValues[3].Text = game ? _gameP95 : _webP95;
            _resultDetail.Text = running ? "Elapsed time is live; totals and latency are returned when the engine finishes."
                : summary == null ? "No completed results yet."
                    : game ? "Completed session and login totals. Probes can add failure events after a successful login."
                        : "Completed request totals. HTTP 429 and transport errors are listed separately below.";
            _output.Text = running
                ? stopping ? "Stop requested. Waiting for in-flight connections or requests to finish; their existing timeouts still apply."
                    : "Test running. You can switch between Game socket and WebAPI; each test has its own Stop button."
                : report ?? "No test has run yet. Configure a target on the left, then start a test.";
        }

        private void UpdateTransportFields()
        {
            if (_tlsButton == null || _gameTransport == null) return;
            bool tls = _gameTransport.SelectedIndex == 1;
            _tlsButton.Enabled = tls;
            _tlsSummary.Text = tls ? _tlsSettings.Summary : "Direct TCP · no TLS";
        }

        private void UpdateModeFields()
        {
            if (_hold == null || _ka == null) return;
            _hold.Enabled = _mode.SelectedIndex != 0;
            _ka.Enabled = _mode.SelectedIndex == 2;
        }

        private void UpdateAccountFields()
        {
            if (_user == null || _token == null || _createAccounts == null) return;
            _user.Enabled = _token.Enabled = !_createAccounts.Checked;
        }

        private void UpdateWebFields()
        {
            if (_webUser == null || _webPass == null) return;
            _webUser.Enabled = _webPass.Enabled = _endpoint.SelectedIndex == 0;
        }

        private static int Number(TextBox input, string label, int minimum, int maximum = int.MaxValue)
        {
            int value;
            if (!int.TryParse(input.Text.Trim(), out value) || value < minimum || value > maximum)
            {
                input.Focus(); input.SelectAll();
                throw new ArgumentException(label + " must be a whole number from " + minimum.ToString("N0") + " to " + maximum.ToString("N0") + ".");
            }
            return value;
        }

        private static TableLayoutPanel Stack()
        {
            TableLayoutPanel panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static TableLayoutPanel Grid(int columns)
        {
            TableLayoutPanel grid = new TableLayoutPanel { ColumnCount = columns, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            for (int i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            return grid;
        }

        private static Control Group(string title, Control content)
        {
            // TableLayout measures both rows explicitly. GroupBox + Dock.Top
            // clips its last controls on Mono and some font/DPI combinations.
            TableLayoutPanel card = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = 2, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
                Padding = new Padding(8, 3, 8, 4), Margin = new Padding(0, 0, 0, 5)
            };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label { Text = title, AutoSize = true, Dock = DockStyle.Fill, Tag = "heading", Margin = new Padding(0, 0, 0, 3) }, 0, 0);
            content.Dock = DockStyle.Fill;
            content.Margin = new Padding(0);
            card.Controls.Add(content, 0, 1);
            return card;
        }

        private static Label Note(string text)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(3, 3, 3, 10) };
        }

        private TextBox AddField(TableLayoutPanel grid, string label, string value, int column, int row, string hint = null)
        {
            TableLayoutPanel field = Stack();
            field.Margin = new Padding(0, 1, 8, 4);
            Label caption = new Label { Text = label, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 2) };
            TextBox input = new TextBox { Text = value, Dock = DockStyle.Top, Margin = new Padding(0) };
            field.Controls.Add(caption); field.Controls.Add(input);
            if (hint != null) { _tips.SetToolTip(input, hint); _tips.SetToolTip(caption, hint); }
            grid.Controls.Add(field, column, row);
            return input;
        }

        private static ComboBox AddChoice(TableLayoutPanel grid, string label, int column, int row, params string[] items)
        {
            TableLayoutPanel field = Stack();
            field.Margin = new Padding(0, 1, 8, 4);
            field.Controls.Add(new Label { Text = label, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 2) });
            ComboBox choice = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0) };
            choice.Items.AddRange(items); choice.SelectedIndex = 0;
            field.Controls.Add(choice); grid.Controls.Add(field, column, row);
            return choice;
        }

        private Control CsvField(out TextBox input)
        {
            TableLayoutPanel row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            TextBox path = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 8, 5) };
            _tips.SetToolTip(path, "Optional CSV path. One result row is written per session/request when the run finishes.");
            Button browse = MakeButton("Save CSV…", delegate
            {
                using (SaveFileDialog dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*", DefaultExt = "csv", AddExtension = true, FileName = path.Text })
                    if (dialog.ShowDialog(this) == DialogResult.OK) path.Text = dialog.FileName;
            });
            row.Controls.Add(path, 0, 0); row.Controls.Add(browse, 1, 0);
            input = path;
            return row;
        }

        private static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 3) };
        }

        private static Button MakeButton(string text, EventHandler click, string style = null)
        {
            Button button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 2, 8, 2), Tag = style };
            button.Click += click;
            return button;
        }

        private static string NullIfEmpty(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
    }
}
