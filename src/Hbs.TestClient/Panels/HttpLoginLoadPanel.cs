using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Stress;

namespace Hbs.TestClient
{
    /// <summary>Runs incremental login bursts directly against a user-selected HTTP server.</summary>
    public sealed class HttpLoginLoadPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 18000 };
        private readonly TextBox _url = new TextBox { Text = "http://127.0.0.1:8088", Dock = DockStyle.Top };
        private readonly TextBox _stages = new TextBox { Text = "1,100,250,500,700,1000", Dock = DockStyle.Top };
        private readonly TextBox _responseSeconds = new TextBox { Text = "15", Dock = DockStyle.Top };
        private readonly TextBox _connectSeconds = new TextBox { Text = "20", Dock = DockStyle.Top };
        private readonly ComboBox _accountMode = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox _username = new TextBox { Dock = DockStyle.Top };
        private readonly TextBox _password = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true };
        private readonly TextBox _csv = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Label _accountInfo = new Label { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(380, 0), Tag = "muted" };
        private readonly CheckBox _continue = new CheckBox { Text = "Continue after a failed stage", AutoSize = true, Dock = DockStyle.Top };
        private readonly Button _run = Button("Run login test", "primary");
        private readonly Button _stop = Button("Stop", "danger");
        private readonly Button _export = Button("Export JSON…");
        private readonly Button _browse = Button("Choose CSV…");
        private readonly Label _status = new Label { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted" };
        private readonly Label _error = new Label { AutoSize = true, Dock = DockStyle.Fill, Tag = "danger" };
        private readonly Label _resultsSummary = new Label { AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Text = "No test has run yet." };
        private readonly DataGridView _results = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle
        };
        private readonly TextBox _details = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            WordWrap = false, Tag = "code"
        };
        private readonly Control _settings;
        private List<HttpLoginAccount> _importedAccounts;
        private HttpLoginBurstReport _report;
        private CancellationTokenSource _cancellation;
        private Stopwatch _clock;
        private bool _running, _stopping;
        private volatile bool _shutdown;
        private int _generation;
        private string _phase = "Ready";

        public HttpLoginLoadPanel(Action<string> log)
        {
            _log = log ?? delegate { };
            Tag = "canvas";
            _accountMode.Items.AddRange(new object[] { "One existing account (repeated)", "Distinct accounts from CSV" });
            _accountMode.SelectedIndex = 0;
            _accountMode.SelectedIndexChanged += delegate { UpdateAccountMode(); };
            _browse.Click += delegate { BrowseAccounts(); };
            _run.Click += async delegate { await StartAsync(); };
            _stop.Click += delegate { Stop(); };
            _export.Click += delegate { Export(); };
            _tips.SetToolTip(_stages, "Increasing simultaneous connections per stage. One source IP has limited TCP ports; use distributed generators for one million.");
            _tips.SetToolTip(_csv, "CSV: username,password[,playerId[,passToken]]. Each account must already exist on the target server.");
            _tips.SetToolTip(_responseSeconds, "Each request must receive the complete response within this deadline after it is sent.");

            SplitContainer split = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Size = new Size(1140, 650),
                Panel1MinSize = 410, Panel2MinSize = 360, SplitterDistance = 490, SplitterWidth = 7,
                FixedPanel = FixedPanel.Panel1
            };
            TableLayoutPanel left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            TableLayoutPanel settings = Stack();
            _settings = settings;
            settings.Controls.Add(Group("Target", Fields(Field("Base URL", _url))));
            TableLayoutPanel load = Stack();
            load.Controls.Add(Field("Stages (simultaneous logins)", _stages));
            TableLayoutPanel deadlines = Grid(2);
            deadlines.Controls.Add(Field("Response deadline (seconds)", _responseSeconds), 0, 0);
            deadlines.Controls.Add(Field("Connect deadline (seconds)", _connectSeconds), 1, 0);
            load.Controls.Add(deadlines);
            load.Controls.Add(_continue);
            load.Controls.Add(Note("A single source IP is limited by its TCP port range. A one-million-connection test needs multiple generators."));
            settings.Controls.Add(Group("Load profile", load));
            TableLayoutPanel accounts = Stack();
            accounts.Controls.Add(Field("Account mode", _accountMode));
            TableLayoutPanel credentials = Grid(2);
            credentials.Controls.Add(Field("Existing username", _username), 0, 0);
            credentials.Controls.Add(Field("Password", _password), 1, 0);
            accounts.Controls.Add(credentials);
            TableLayoutPanel csvRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 4, 0, 2) };
            csvRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            csvRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            csvRow.Controls.Add(_csv, 0, 0); csvRow.Controls.Add(_browse, 1, 0);
            accounts.Controls.Add(csvRow);
            accounts.Controls.Add(_accountInfo);
            settings.Controls.Add(Group("Existing HTTP accounts", accounts));
            settings.Controls.Add(Note("This sends real logins to the selected server. Successful logins update last-login state and can replace pending game-login pairing for this source IP. Use test accounts."));
            scroll.Controls.Add(settings);
            left.Controls.Add(scroll, 0, 0);
            left.Controls.Add(_error, 0, 1);
            TableLayoutPanel actions = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.Controls.Add(_run, 0, 0); actions.Controls.Add(_stop, 1, 0); actions.Controls.Add(_status, 2, 0);
            left.Controls.Add(actions, 0, 2);
            split.Panel1.Controls.Add(left);
            split.Panel2.Controls.Add(BuildResults());
            Controls.Add(split);
            UiTheme.Apply(this);
            UpdateAccountMode();
            UiTick();
        }

        private Control BuildResults()
        {
            TableLayoutPanel right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(0, 4, 0, 0) };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.Controls.Add(new Label { Text = "Incremental login results", AutoSize = true, Tag = "heading" }, 0, 0);
            right.Controls.Add(_resultsSummary, 0, 1);
            _results.Columns.Add("requested", "Requested");
            _results.Columns.Add("connected", "Connected");
            _results.Columns.Add("success", "Success");
            _results.Columns.Add("failed", "Failed");
            _results.Columns.Add("p95", "p95 ms");
            _results.Columns.Add("time", "Burst s");
            right.Controls.Add(_results, 0, 2);
            right.Controls.Add(_details, 0, 3);
            right.Controls.Add(_export, 0, 4);
            return right;
        }

        private void BrowseAccounts()
        {
            using (var dialog = new OpenFileDialog { Filter = "Accounts CSV (*.csv)|*.csv|All files (*.*)|*.*", CheckFileExists = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (new FileInfo(dialog.FileName).Length > 64L * 1024 * 1024) throw new FormatException("Account CSV exceeds the file size limit.");
                    List<HttpLoginAccount> accounts = HttpLoginAccountCsv.Parse(File.ReadAllText(dialog.FileName));
                    _importedAccounts = accounts;
                    _csv.Text = dialog.FileName;
                    _error.Text = string.Empty;
                    _accountMode.SelectedIndex = 1;
                    UpdateAccountMode();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
                {
                    _error.Text = "Could not import account CSV: " + ex.Message;
                }
            }
        }

        private void UpdateAccountMode()
        {
            bool csv = _accountMode.SelectedIndex == 1;
            _username.Enabled = _password.Enabled = !csv;
            _browse.Enabled = csv;
            _accountInfo.Text = csv
                ? (_importedAccounts == null ? "Choose a CSV with existing username,password[,playerId[,passToken]] rows." : _importedAccounts.Count.ToString("N0") + " distinct accounts loaded.")
                : "Each request uses the same account. This does not simulate distinct users.";
        }

        private async Task StartAsync()
        {
            if (_running || _shutdown) return;
            HttpLoginBurstOptions options;
            try
            {
                IList<int> stages = HttpLoginBurst.ParseStages(_stages.Text);
                int responseSeconds = Number(_responseSeconds, "Response deadline", 1, 3600);
                int connectSeconds = Number(_connectSeconds, "Connect deadline", 1, 3600);
                bool repeat = _accountMode.SelectedIndex == 0;
                IList<HttpLoginAccount> accounts = repeat
                    ? new List<HttpLoginAccount> { new HttpLoginAccount { Username = _username.Text.Trim(), Password = _password.Text } }
                    : _importedAccounts;
                options = new HttpLoginBurstOptions { BaseUrl = _url.Text.Trim(), Stages = stages, Accounts = accounts,
                    RepeatOneAccount = repeat, ResponseTimeoutMs = responseSeconds * 1000, ConnectTimeoutMs = connectSeconds * 1000,
                    ContinueAfterFailure = _continue.Checked };
                if (accounts == null || accounts.Count == 0) throw new ArgumentException("Select an account CSV or enter an existing account.");
                if (repeat && (string.IsNullOrWhiteSpace(_username.Text) || string.IsNullOrEmpty(_password.Text)))
                    throw new ArgumentException("Enter the existing account username and password.");
                if (!repeat && accounts.Count < stages[stages.Count - 1])
                    throw new ArgumentException("The CSV needs at least " + stages[stages.Count - 1].ToString("N0") + " distinct accounts.");
            }
            catch (ArgumentException ex) { _error.Text = ex.Message; return; }

            _error.Text = string.Empty;
            _report = null;
            _results.Rows.Clear();
            _details.Clear();
            _running = true; _stopping = false; _phase = "Starting";
            _clock = Stopwatch.StartNew();
            _cancellation = new CancellationTokenSource();
            int generation = ++_generation;
            UiTick();
            _log("HTTP login load: starting a direct-server test.");
            try
            {
                HttpLoginBurstReport report = await Task.Run(() => HttpLoginBurst.RunAsync(options,
                    phase => Post(generation, () => { _phase = phase; UiTick(); }),
                    stage => Post(generation, () => AddStage(stage)), _cancellation.Token));
                if (_shutdown || IsDisposed) return;
                _report = report;
                _results.Rows.Clear(); _details.Clear();
                foreach (HttpLoginBurstStage stage in report.Stages) AddStage(stage);
                _phase = report.Stopped ? "Stopped" : report.Passed ? "Passed" : "Failed";
                _resultsSummary.Text = report.Stopped ? "Stopped; completed stages are available to export."
                    : report.Passed ? "All requested stages passed." : "At least one stage failed or was not completed.";
                _log("HTTP login load: " + _phase.ToLowerInvariant() + ".");
            }
            catch (Exception ex)
            {
                if (_shutdown || IsDisposed) return;
                _phase = "Failed";
                _error.Text = ex.GetType().Name + ": " + ex.Message;
                _resultsSummary.Text = "The test could not complete.";
                _log("HTTP login load: failed: " + ex.GetType().Name);
            }
            finally
            {
                if (_cancellation != null) _cancellation.Dispose();
                _cancellation = null;
                _running = false; _stopping = false;
                if (_clock != null) _clock.Stop();
                if (!_shutdown && !IsDisposed) UiTick();
            }
        }

        private void AddStage(HttpLoginBurstStage stage)
        {
            string failures = string.Join(", ", stage.Outcomes.OrderBy(item => item.Key).Select(item => item.Key + "=" + item.Value.ToString("N0")));
            _results.Rows.Add(stage.Requested.ToString("N0"), stage.ConnectedBeforeBurst.ToString("N0"), stage.Success.ToString("N0"),
                (stage.Requested - stage.Success).ToString("N0"), stage.P95Ms.HasValue ? stage.P95Ms.Value.ToString("0.0") : "—", stage.WallSeconds.ToString("0.000"));
            _details.AppendText("Stage " + stage.Requested.ToString("N0") + ": " + (stage.Passed ? "PASS" : "FAIL") + " · " + failures +
                (stage.NotAttempted == null ? " · connect " + stage.ConnectSeconds.ToString("0.000") + " s · send " + stage.SendSeconds.ToString("0.000") + " s" : " · " + stage.NotAttempted) + "\r\n");
            _resultsSummary.Text = "Latest stage: " + stage.Success.ToString("N0") + " / " + stage.Requested.ToString("N0") + " successful responses.";
        }

        private void Stop()
        {
            if (!_running || _stopping) return;
            _stopping = true; _phase = "Stopping";
            CancelAsync(_cancellation);
            UiTick();
        }

        private void Export()
        {
            if (_report == null) return;
            using (var dialog = new SaveFileDialog { Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*", DefaultExt = "json", AddExtension = true, FileName = "http-login-results.json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dialog.FileName, _report.ToJson() + Environment.NewLine); _log("HTTP login load: aggregate JSON exported."); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { _error.Text = "Could not save results: " + ex.Message; }
            }
        }

        private void Post(int generation, Action action)
        {
            if (_shutdown || IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke((MethodInvoker)delegate { if (!_shutdown && !IsDisposed && _running && _generation == generation) action(); }); }
            catch (InvalidOperationException) { }
        }

        public void UiTick()
        {
            if (_shutdown || IsDisposed) return;
            _run.Enabled = !_running;
            _stop.Enabled = _running && !_stopping;
            _settings.Enabled = !_running;
            _export.Enabled = !_running && _report != null;
            _status.Text = _phase + (_clock == null ? "" : " · " + _clock.Elapsed.ToString(@"hh\:mm\:ss"));
            _status.ForeColor = _running ? UiTheme.Accent : _phase == "Failed" ? UiTheme.Danger : UiTheme.Muted;
        }

        public void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            CancelAsync(_cancellation);
        }

        private static void CancelAsync(CancellationTokenSource cancellation)
        {
            if (cancellation == null) return;
            Task.Run(delegate { try { cancellation.Cancel(); } catch (ObjectDisposedException) { } });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shutdown(); _tips.Dispose(); }
            base.Dispose(disposing);
        }

        private static int Number(TextBox input, string name, int minimum, int maximum)
        {
            int value;
            if (!int.TryParse(input.Text.Trim(), out value) || value < minimum || value > maximum)
                throw new ArgumentException(name + " must be between " + minimum + " and " + maximum + " seconds.");
            return value;
        }
        private static Button Button(string text, string role = null)
        {
            return new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 2, 8, 2), Tag = role };
        }
        private static TableLayoutPanel Stack()
        {
            var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }
        private static TableLayoutPanel Grid(int columns)
        {
            var panel = new TableLayoutPanel { ColumnCount = columns, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            for (int i = 0; i < columns; i++) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            return panel;
        }
        private static TableLayoutPanel Field(string label, Control input)
        {
            var panel = Stack(); panel.Margin = new Padding(0, 2, 8, 6);
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Dock = DockStyle.Fill });
            panel.Controls.Add(input);
            return panel;
        }
        private static TableLayoutPanel Fields(params Control[] controls)
        {
            var panel = Stack(); foreach (Control control in controls) panel.Controls.Add(control); return panel;
        }
        private static Control Group(string title, Control content)
        {
            var panel = Stack(); panel.Padding = new Padding(8, 4, 8, 4); panel.Margin = new Padding(0, 0, 0, 6);
            panel.Controls.Add(new Label { Text = title, AutoSize = true, Dock = DockStyle.Fill, Tag = "heading" });
            panel.Controls.Add(content); return panel;
        }
        private static Label Note(string text)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(450, 0), Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(3, 5, 3, 8) };
        }
    }
}
