using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Binary;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.TestClient
{
    /// <summary>
    /// One interactive game session: full login FSM (10100 → 20100 → 10101 →
    /// 20104/20103 → SecretBox phase), keepalives, and a live view of the
    /// session state, nonces and counters.
    /// </summary>
    public class ConnectionPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;

        private TextBox _host;
        private TextBox _port;
        private TextBox _userId;
        private TextBox _token;
        private TextBox _minor;

        private Button _connect;
        private Button _login;
        private Button _keepAlive;
        private Button _visit;
        private Button _closeBtn;

        private readonly Label _state = MakeStatus();
        private readonly Label _player = MakeStatus();
        private readonly Label _burst = MakeStatus();
        private readonly Label _nonces = MakeStatus();
        private readonly Label _counters = MakeStatus();

        private GameSession _session;
        private LoginResult _lastLogin;
        private long _cryptoFailures;

        public ConnectionPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;

            TableLayoutPanel grid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 210,
                ColumnCount = 4,
                AutoSize = false,
                Padding = new Padding(10)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _host = AddRow(grid, "Host", "127.0.0.1");
            _port = AddRow(grid, "Port", "9339");
            _userId = AddRow(grid, "UserID", "0", "0 or empty → the server CREATES a new account (quirk)");
            _token = AddRow(grid, "UserToken", "", "empty → account creation; wrong token + positive id logs in anyway");
            _minor = AddRow(grid, "Minor version", "125", "server gate: anything but 30.125 is rejected with 20103 code 8");

            TableLayoutPanel buttons = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 5, Padding = new Padding(10, 4, 10, 4) };
            for (int i = 0; i < 5; i++)
            {
                buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            }
            _connect = MakeButton("Connect (10100)", delegate { Run(SafeConnect); });
            _login = MakeButton("Login (10101)", delegate { Run(SafeLogin); });
            _keepAlive = MakeButton("KeepAlive (10108)", delegate { Run(SafeKeepAlive); });
            _visit = MakeButton("Visit home (14113)", delegate { Run(SafeVisit); });
            _closeBtn = MakeButton("Close", delegate { Run(SafeClose); });
            buttons.Controls.Add(_connect, 0, 0);
            buttons.Controls.Add(_login, 1, 0);
            buttons.Controls.Add(_keepAlive, 2, 0);
            buttons.Controls.Add(_visit, 3, 0);
            buttons.Controls.Add(_closeBtn, 4, 0);

            TableLayoutPanel status = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddStatus(status, "Session", _state);
            AddStatus(status, "Login", _player);
            AddStatus(status, "Burst", _burst);
            AddStatus(status, "Nonces", _nonces);
            AddStatus(status, "Counters", _counters);

            Controls.Add(status);
            Controls.Add(buttons);
            Controls.Add(grid);
        }

        /// <summary>The live session (may be null) — the Builder tab sends on it.</summary>
        public GameSession Session
        {
            get { return _session; }
        }

        public void Shutdown()
        {
            GameSession s = _session;
            if (s != null)
            {
                s.Close();
            }
        }

        public void UiTick()
        {
            GameSession s = _session;
            if (s == null)
            {
                _state.Text = "no session";
                _nonces.Text = "-";
                _counters.Text = "-";
                return;
            }
            _state.Text = s.State + (s.IsUsable ? " (usable)" : "");
            string snonce = s.SNonceHex == null ? "-" : s.SNonceHex.Substring(0, Math.Min(16, s.SNonceHex.Length)) + "…";
            string rnonce = s.RNonceHex == null ? "-" : s.RNonceHex.Substring(0, Math.Min(16, s.RNonceHex.Length)) + "…";
            _nonces.Text = "SNonce " + snonce + "   RNonce " + rnonce + "   cryptoFailures " + (_cryptoFailures + s.CryptoFailures);
            _counters.Text = "in " + s.BytesIn + " B / " + s.FramesReceived + " frames   out " + s.BytesOut + " B / " + s.FramesSent + " frames";
        }

        // ---------------------------------------------------------------- actions

        private void Run(Func<Task> action)
        {
            Task.Run(async delegate
            {
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    _log("error: " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        private GameSessionOptions OptionsFromUi()
        {
            GameSessionOptions o = GameSessionOptions.CreateDefault(
                _host.Text.Trim(), int.Parse(_port.Text.Trim()), 0, "");
            long uid;
            if (long.TryParse(_userId.Text.Trim(), out uid))
            {
                o.UserID = uid;
            }
            o.UserToken = _token.Text;
            int minor;
            if (int.TryParse(_minor.Text.Trim(), out minor))
            {
                o.MinorVersion = minor;
            }
            o.WaitForBurst = true;
            return o;
        }

        private async Task SafeConnect()
        {
            Shutdown();
            GameSessionOptions o = OptionsFromUi();
            GameSession s = new GameSession();
            s.Log += delegate(string line) { _log(line); };
            s.CryptoSyncFailed += delegate(string message) { _log("! " + message); };
            _cryptoFailures = 0;
            _session = s;
            await s.ConnectAsync(o);
            _log("connected to " + o.Host + ":" + o.Port);
        }

        private async Task SafeLogin()
        {
            if (_session == null || !_session.IsUsable)
            {
                await SafeConnect();
            }
            _lastLogin = await _session.LoginAsync(OptionsFromUi());
            _log("login outcome: " + _lastLogin.Outcome + " playerId=" + _lastLogin.PlayerId
                + (_lastLogin.ErrorCode != 0 ? " errorCode=" + _lastLogin.ErrorCode : ""));
        }

        private async Task SafeKeepAlive()
        {
            if (_session == null || !_session.IsUsable)
            {
                _log("no usable session — Connect+Login first");
                return;
            }
            _session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
            Frame ok = await _session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            _log(ok != null ? "10108 → 20108 ok" : "10108: no 20108 within 4 s");
        }

        private async Task SafeVisit()
        {
            if (_session == null || !_session.IsUsable)
            {
                _log("no usable session — Connect+Login first");
                return;
            }
            ByteWriter w = new ByteWriter();
            w.AddLong(_lastLogin != null && _lastLogin.PlayerId > 0 ? _lastLogin.PlayerId : 100000);
            w.AddInt(0);
            _session.SendFrame(MessageIds.VisitHome, w.ToArray(), 1);
            Frame visited = await _session.WaitFrameAsync(MessageIds.VisitedHomeData, 4000);
            _log(visited != null
                ? "14113 → 24113 ok (" + visited.Payload.Length + "B decrypted)"
                : "14113: no 24113 within 4 s");
        }

        private async Task SafeClose()
        {
            if (_session != null)
            {
                _session.Close();
                _log("session closed");
            }
            await Task.FromResult(0);
        }

        // ---------------------------------------------------------------- layout helpers

        private static TextBox AddRow(TableLayoutPanel grid, string label, string value, string hint = null)
        {
            int row = grid.RowCount;
            grid.RowCount = row + 1;
            grid.Controls.Add(new Label { Text = label, TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, row);
            TextBox box = new TextBox { Text = value, Dock = DockStyle.Fill };
            if (hint != null)
            {
                new ToolTip().SetToolTip(box, hint);
            }
            grid.Controls.Add(box, 1, row);
            grid.SetColumnSpan(box, 3);
            return box;
        }

        private static Label MakeStatus()
        {
            return new Label { Text = "-", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        }

        private static void AddStatus(TableLayoutPanel grid, string label, Label value)
        {
            int row = grid.RowCount;
            grid.RowCount = row + 1;
            grid.Controls.Add(new Label { Text = label, TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, row);
            grid.Controls.Add(value, 1, row);
        }

        private static Button MakeButton(string text, EventHandler onClick)
        {
            Button b = new Button { Text = text, Dock = DockStyle.Fill, Height = 30 };
            b.Click += onClick;
            return b;
        }
    }
}
