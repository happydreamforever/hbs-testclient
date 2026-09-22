using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Stress;

namespace Hbs.TestClient
{
    /// <summary>
    /// Load generation for both transports. Game side: N full login FSMs with
    /// ramp + semaphore, login/hold/keepalive modes, per-session CSV, and the
    /// oversized/coalesced wire probes; Hung (SAEA pool exhausted) is counted
    /// separately. Web side: workers x requests against the JSON API with 429s
    /// broken out and an optional pace-to-the-limit mode.
    /// </summary>
    public class StressPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;

        // game options
        private TextBox _host;
        private TextBox _port;
        private TextBox _sessions;
        private TextBox _ramp;
        private TextBox _concurrency;
        private ComboBox _mode;
        private TextBox _hold;
        private TextBox _ka;
        private TextBox _user;
        private TextBox _token;
        private CheckBox _createAccounts;
        private CheckBox _oversized;
        private CheckBox _coalesced;
        private TextBox _gameCsv;

        // web options
        private TextBox _url;
        private TextBox _requests;
        private TextBox _workers;
        private ComboBox _endpoint;
        private TextBox _webUser;
        private TextBox _webPass;
        private CheckBox _pace;
        private TextBox _webCsv;

        private Button _gameRun;
        private Button _gameCancel;
        private Button _webRun;
        private Button _webCancel;
        private TextBox _output;

        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private volatile bool _gameRunning;
        private volatile bool _webRunning;
        private StressCounters _liveGame;
        private StressCounters _liveWeb;
        private readonly Label _status = new Label { Text = "idle", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

        public StressPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;

            TabControl modes = new TabControl { Dock = DockStyle.Fill };

            // ------------------------------------------------------------ game tab
            TableLayoutPanel game = MakeStack();
            TableLayoutPanel g = MakeGrid(6);
            _host = AddCell(g, "Host", "127.0.0.1", 0);
            _port = AddCell(g, "Port", "9339", 1);
            _sessions = AddCell(g, "Sessions (N)", "50", 2);
            _ramp = AddCell(g, "Ramp /s", "25", 0);
            _concurrency = AddCell(g, "Max concurrent", "50", 1);
            _mode = AddCombo(g, "Mode", 2, "login", "hold", "keepalive");
            _hold = AddCell(g, "Hold seconds", "10", 0, "hold/keepalive duration");
            _ka = AddCell(g, "KeepAlive ms", "3000", 1);
            _user = AddCell(g, "UserID", "100000", 2, "MUST be a real account id (or enable account creation below)");
            _token = AddCell(g, "UserToken", "hbs-stress", 0, "fixed creds by default — UserID<=0/empty token makes the server CREATE accounts");
            TableLayoutPanel ga = new TableLayoutPanel { Dock = DockStyle.Top, Height = 30, ColumnCount = 3 };
            ga.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            _createAccounts = new CheckBox { Text = "Create an account per session (UserID<=0) — opt-in", Dock = DockStyle.Fill };
            _oversized = new CheckBox { Text = "Oversized probe (2100 B)", Dock = DockStyle.Fill };
            _coalesced = new CheckBox { Text = "Coalesced probe (2 frames/1 write)", Dock = DockStyle.Fill };
            ga.Controls.Add(_createAccounts, 0, 0);
            ga.Controls.Add(_oversized, 1, 0);
            ga.Controls.Add(_coalesced, 2, 0);
            TableLayoutPanel gCsv = MakeGrid(3);
            _gameCsv = AddCell(gCsv, "Per-session CSV", "", 0, "optional; one row per session");
            _gameRun = MakeButton("Run game stress", delegate { RunGame(); });
            _gameCancel = MakeButton("Cancel", delegate { _cancel.Cancel(); });
            _gameCancel.Enabled = false;
            TableLayoutPanel gBtns = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 3, Padding = new Padding(10, 2, 10, 2) };
            gBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
            gBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            gBtns.Controls.Add(_gameRun, 0, 0);
            gBtns.Controls.Add(_gameCancel, 1, 0);
            game.Controls.Add(gBtns);
            game.Controls.Add(gCsv);
            game.Controls.Add(ga);
            game.Controls.Add(g);
            modes.TabPages.Add(MakeTabPage("Game socket", game));

            // ------------------------------------------------------------ web tab
            TableLayoutPanel web = MakeStack();
            TableLayoutPanel w = MakeGrid(6);
            _url = AddCell(w, "Base URL", "http://127.0.0.1:8088", 0);
            _requests = AddCell(w, "Requests (-n)", "50", 1);
            _workers = AddCell(w, "Workers", "8", 2);
            _endpoint = AddCombo(w, "Endpoint", 0, "login", "register", "players", "player", "alliances");
            _webUser = AddCell(w, "Existing user", "tester", 1);
            _webPass = AddCell(w, "Password", "testpass", 2);
            TableLayoutPanel wa = new TableLayoutPanel { Dock = DockStyle.Top, Height = 30, ColumnCount = 2 };
            wa.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _pace = new CheckBox { Text = "Pace to the 10/min limit when 429s start", Dock = DockStyle.Fill };
            wa.Controls.Add(_pace, 0, 0);
            TableLayoutPanel wCsv = MakeGrid(3);
            _webCsv = AddCell(wCsv, "CSV", "", 0);
            _webRun = MakeButton("Run web stress", delegate { RunWeb(); });
            _webCancel = MakeButton("Cancel", delegate { _cancel.Cancel(); });
            _webCancel.Enabled = false;
            TableLayoutPanel wBtns = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 3, Padding = new Padding(10, 2, 10, 2) };
            wBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
            wBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            wBtns.Controls.Add(_webRun, 0, 0);
            wBtns.Controls.Add(_webCancel, 1, 0);
            web.Controls.Add(wBtns);
            web.Controls.Add(wCsv);
            web.Controls.Add(wa);
            web.Controls.Add(w);
            modes.TabPages.Add(MakeTabPage("WebAPI", web));

            // ------------------------------------------------------------ status + output
            TableLayoutPanel status = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 24, ColumnCount = 2, Padding = new Padding(10, 0, 10, 0) };
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            status.Controls.Add(new Label { Text = "Status", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, 0);
            status.Controls.Add(_status, 1, 0);

            _output = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = Color.FromArgb(16, 16, 22),
                ForeColor = Color.FromArgb(200, 200, 160),
                Font = new Font(FontFamily.GenericMonospace, 8.75f)
            };

            Controls.Add(modes);
            Controls.Add(status);
            Controls.Add(_output);
        }

        public void Shutdown()
        {
            _cancel.Cancel();
        }

        public void UiTick()
        {
            string state = "";
            if (_gameRunning)
            {
                state += "game: running " + (_liveGame == null ? "" : _liveGame.Attempted + " attempted, "
                    + _liveGame.LoggedIn + " logged in, " + _liveGame.Hung + " hung, " + _liveGame.CryptoFailed + " crypto");
            }
            if (_webRunning)
            {
                if (state.Length > 0)
                {
                    state += "   |   ";
                }
                state += "web: running " + (_liveWeb == null ? "" : _liveWeb.Attempted + " attempted, "
                    + _liveWeb.Succeeded + " ok, " + _liveWeb.RateLimited + " x 429");
            }
            _status.Text = state.Length == 0 ? "idle" : state;
            _gameCancel.Enabled = _gameRunning;
            _webCancel.Enabled = _webRunning;
        }

        // ------------------------------------------------------------------ game run

        private void RunGame()
        {
            if (_gameRunning)
            {
                return;
            }
            GameStressOptions o = GameStressOptions.CreateDefault(_host.Text.Trim(), int.Parse(_port.Text.Trim()));
            o.Sessions = int.Parse(_sessions.Text.Trim());
            o.RampPerSecond = int.Parse(_ramp.Text.Trim());
            o.MaxConcurrent = Math.Max(1, int.Parse(_concurrency.Text.Trim()));
            string mode = (string)_mode.SelectedItem;
            if (mode == "hold")
            {
                o.Mode = GameStressMode.HoldOpen;
            }
            else if (mode == "keepalive")
            {
                o.Mode = GameStressMode.KeepAliveLoop;
            }
            o.HoldSeconds = int.Parse(_hold.Text.Trim());
            o.KeepAliveIntervalMs = int.Parse(_ka.Text.Trim());
            o.UserId = long.Parse(_user.Text.Trim());
            o.UserToken = _token.Text;
            o.CreateAccountPerSession = _createAccounts.Checked;
            o.OversizedProbe = _oversized.Checked;
            o.CoalescedProbe = _coalesced.Checked;
            o.CsvPath = NullIfEmpty(_gameCsv.Text);
            StartRun(delegate(CancellationToken ct) { return GameStress.RunAsync(o, line => _log("[stress] " + line), ct); },
                delegate(StressSummary s) { _liveGame = s.Counters; },
                delegate { _gameRunning = true; },
                delegate { _gameRunning = false; });
        }

        private void RunWeb()
        {
            if (_webRunning)
            {
                return;
            }
            WebStressOptions o = WebStressOptions.CreateDefault(_url.Text.Trim());
            o.Requests = int.Parse(_requests.Text.Trim());
            o.Workers = Math.Max(1, int.Parse(_workers.Text.Trim()));
            string endpoint = (string)_endpoint.SelectedItem;
            if (endpoint == "register")
            {
                o.Endpoint = WebStressEndpoint.Register;
            }
            else if (endpoint == "players")
            {
                o.Endpoint = WebStressEndpoint.Players;
            }
            else if (endpoint == "player")
            {
                o.Endpoint = WebStressEndpoint.Player;
            }
            else if (endpoint == "alliances")
            {
                o.Endpoint = WebStressEndpoint.Alliances;
            }
            o.ExistingUsername = NullIfEmpty(_webUser.Text);
            o.ExistingPassword = NullIfEmpty(_webPass.Text);
            o.PaceUnderRateLimit = _pace.Checked;
            o.CsvPath = NullIfEmpty(_webCsv.Text);
            StartRun(delegate(CancellationToken ct) { return WebStress.RunAsync(o, line => _log("[webstress] " + line), ct); },
                delegate(StressSummary s) { _liveWeb = s.Counters; },
                delegate { _webRunning = true; },
                delegate { _webRunning = false; });
        }

        private void StartRun(Func<CancellationToken, Task<StressSummary>> run, Action<StressSummary> capture, Action markRunning, Action markDone)
        {
            markRunning();
            CancellationToken ct = _cancel.Token;
            Task.Run(async delegate
            {
                try
                {
                    StressSummary summary = await run(ct);
                    capture(summary);
                    Append("=== summary ===\r\n" + summary);
                }
                catch (Exception ex)
                {
                    Append("run failed: " + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    markDone();
                }
            });
        }

        private void Append(string text)
        {
            if (InvokeRequired)
            {
                BeginInvoke((MethodInvoker)delegate { Append(text); });
                return;
            }
            _output.AppendText(text + Environment.NewLine + Environment.NewLine);
        }

        // ------------------------------------------------------------------ layout helpers

        private static TableLayoutPanel MakeStack()
        {
            return new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(4) };
        }

        private static TabPage MakeTabPage(string title, Control content)
        {
            TabPage page = new TabPage(title);
            page.Controls.Add(content);
            return page;
        }

        private static TableLayoutPanel MakeGrid(int columns)
        {
            TableLayoutPanel g = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = columns, Padding = new Padding(10, 2, 10, 2) };
            for (int i = 0; i < columns; i++)
            {
                g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            }
            return g;
        }

        private static TextBox AddCell(TableLayoutPanel g, string label, string value, int column, string hint = null)
        {
            int row = g.RowCount;
            g.RowCount = row + 1;
            Panel cell = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2) };
            Label l = new Label { Text = label, Dock = DockStyle.Top, Height = 16, TextAlign = ContentAlignment.MiddleLeft };
            TextBox box = new TextBox { Text = value, Dock = DockStyle.Fill };
            if (hint != null)
            {
                new ToolTip().SetToolTip(box, hint);
                new ToolTip().SetToolTip(l, hint);
            }
            cell.Controls.Add(box);
            cell.Controls.Add(l);
            g.Controls.Add(cell, column, row);
            return box;
        }

        private static ComboBox AddCombo(TableLayoutPanel g, string label, int column, params string[] items)
        {
            int row = g.RowCount;
            g.RowCount = row + 1;
            Panel cell = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2) };
            Label l = new Label { Text = label, Dock = DockStyle.Top, Height = 16, TextAlign = ContentAlignment.MiddleLeft };
            ComboBox box = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (string item in items)
            {
                box.Items.Add(item);
            }
            box.SelectedIndex = 0;
            cell.Controls.Add(box);
            cell.Controls.Add(l);
            g.Controls.Add(cell, column, row);
            return box;
        }

        private static Button MakeButton(string text, EventHandler onClick)
        {
            Button b = new Button { Text = text, Dock = DockStyle.Fill };
            b.Click += onClick;
            return b;
        }

        private static string NullIfEmpty(string text)
        {
            string trimmed = text == null ? null : text.Trim();
            return string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }
    }
}
