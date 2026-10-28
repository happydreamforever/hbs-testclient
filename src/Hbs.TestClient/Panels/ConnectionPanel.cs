using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Binary;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.TestClient
{
    /// <summary>One interactive session; controls are read only on the UI thread.</summary>
    public class ConnectionPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;
        private readonly TextBox _host = new TextBox { Text = "127.0.0.1", Dock = DockStyle.Fill };
        private readonly TextBox _port = new TextBox { Text = "9339", Dock = DockStyle.Fill };
        private readonly TextBox _userId = new TextBox { Text = "0", Dock = DockStyle.Fill };
        private readonly TextBox _token = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
        private readonly TextBox _minor = new TextBox { Text = "125", Dock = DockStyle.Fill };
        private readonly CheckBox _showToken = new CheckBox { Text = "Show token", AutoSize = true };
        private readonly Label _accountHint = new Label { AutoSize = true, MaximumSize = new Size(430, 0), Tag = "muted" };
        private readonly Label _state = Status();
        private readonly Label _player = Status();
        private readonly Label _burst = Status();
        private readonly Label _nonces = Status();
        private readonly Label _counters = Status();
        private readonly Button _connect;
        private readonly Button _login;
        private readonly Button _keepAlive;
        private readonly Button _visit;
        private readonly Button _close;
        private GameSession _session;
        private LoginResult _lastLogin;
        private bool _busy;
        private volatile bool _shuttingDown;
        private volatile bool _connectInFlight;

        public ConnectionPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;
            AutoScroll = true;
            TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            TableLayoutPanel forms = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            forms.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            forms.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            TableLayoutPanel endpoint = FormGrid();
            AddField(endpoint, "Host", _host);
            AddField(endpoint, "TCP port", _port);
            AddField(endpoint, "Minor version", _minor);
            endpoint.Controls.Add(new Label { Text = "Game protocol 30.125 · default port 9339", AutoSize = true, Tag = "muted" }, 0, endpoint.RowCount++);
            endpoint.SetColumnSpan(endpoint.GetControlFromPosition(0, endpoint.RowCount - 1), 2);
            forms.Controls.Add(Card("Server endpoint", endpoint), 0, 0);
            TableLayoutPanel account = FormGrid();
            AddField(account, "User ID", _userId);
            AddField(account, "User token", _token);
            account.Controls.Add(_showToken, 1, account.RowCount++);
            account.Controls.Add(_accountHint, 0, account.RowCount++);
            account.SetColumnSpan(_accountHint, 2);
            forms.Controls.Add(Card("Player credentials", account), 1, 0);
            root.Controls.Add(forms, 0, 0);
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 8, 0, 8) };
            _connect = ActionButton("Connect TCP", SafeConnect);
            _login = ActionButton("Log in", SafeLogin, "primary");
            _keepAlive = ActionButton("Send keepalive", SafeKeepAlive);
            _visit = ActionButton("Visit home", SafeVisit);
            _close = ActionButton("Disconnect", SafeClose, "danger");
            actions.Controls.AddRange(new Control[] { _connect, _login, _keepAlive, _visit, _close });
            root.Controls.Add(actions, 0, 1);
            TableLayoutPanel details = FormGrid();
            AddField(details, "Session state", _state);
            AddField(details, "Login result", _player);
            AddField(details, "Login burst", _burst);
            AddField(details, "Crypto nonces", _nonces);
            AddField(details, "Traffic", _counters);
            root.Controls.Add(Card("Session details", details), 0, 2);
            Controls.Add(root);
            _showToken.CheckedChanged += delegate { _token.UseSystemPasswordChar = !_showToken.Checked; };
            _userId.TextChanged += delegate { UpdateAccountHint(); };
            _token.TextChanged += delegate { UpdateAccountHint(); };
            UiTheme.Apply(this);
            UpdateAccountHint();
            UiTick();
        }

        public GameSession Session { get { return _session; } }

        public void Shutdown()
        {
            _shuttingDown = true;
            GameSession session = _session;
            // A connection being established is closed by its worker after completion.
            // Closing an unconnected GameSession would consume its one-shot Close guard.
            if (session != null && !_connectInFlight) session.Close();
        }

        public void UiTick()
        {
            GameSession session = _session;
            bool logged = session != null && session.State == SessionState.Logged;
            bool usable = session != null && session.IsUsable;
            UseWaitCursor = _busy;
            _state.Text = _busy ? "Working…  " + (session == null ? string.Empty : session.State.ToString()) :
                session == null ? "Disconnected — ready to connect" : session.State.ToString();
            _state.ForeColor = logged ? UiTheme.Success : UiTheme.Muted;
            _connect.Enabled = !_busy && !usable;
            _login.Enabled = !_busy && !logged;
            _keepAlive.Enabled = _visit.Enabled = !_busy && logged;
            _close.Enabled = !_busy && session != null && session.State != SessionState.Closed;
            _host.Enabled = _port.Enabled = !_busy && !usable;
            _userId.Enabled = _token.Enabled = _minor.Enabled = !_busy && !logged;
            _showToken.Enabled = !_busy;
            if (session == null)
            {
                _nonces.Text = _counters.Text = "—";
                return;
            }
            _nonces.Text = "S " + ShortNonce(session.SNonceHex) + "   R " + ShortNonce(session.RNonceHex) +
                "   crypto failures " + session.CryptoFailures;
            _counters.Text = string.Format("Received {0:N0} B / {1:N0} frames   ·   Sent {2:N0} B / {3:N0} frames",
                session.BytesIn, session.FramesReceived, session.BytesOut, session.FramesSent);
        }

        private async void Run(Func<Task> action)
        {
            if (_busy || _shuttingDown) return;
            _busy = true;
            UiTick();
            try { await action(); }
            catch (Exception ex)
            {
                _log("connection error: " + ex.Message);
                if (!_shuttingDown && !IsDisposed) { _player.Text = ex.Message; _player.ForeColor = UiTheme.Danger; }
            }
            finally
            {
                _busy = false;
                if (!_shuttingDown && !IsDisposed) UiTick();
            }
        }

        private GameSessionOptions OptionsFromUi()
        {
            int port, minor;
            long user;
            if (string.IsNullOrWhiteSpace(_host.Text)) throw new ArgumentException("Enter a server host.");
            if (!int.TryParse(_port.Text, out port) || port < 1 || port > 65535) throw new ArgumentException("Port must be between 1 and 65535.");
            if (!long.TryParse(_userId.Text.Length == 0 ? "0" : _userId.Text, out user)) throw new ArgumentException("User ID must be a whole number.");
            if (!int.TryParse(_minor.Text, out minor) || minor < 0) throw new ArgumentException("Minor version must be a non-negative whole number.");
            GameSessionOptions options = GameSessionOptions.CreateDefault(_host.Text.Trim(), port, user, _token.Text);
            options.MinorVersion = minor;
            options.WaitForBurst = true;
            return options;
        }

        private async Task SafeConnect()
        {
            GameSessionOptions options = OptionsFromUi();
            if (_session != null) _session.Close();
            _lastLogin = null;
            _player.Text = "Not logged in";
            _burst.Text = "—";
            GameSession session = new GameSession();
            session.Log += _log;
            session.CryptoSyncFailed += delegate(string message) { _log("Crypto: " + message); };
            _session = session;
            _connectInFlight = true;
            await Task.Run(async delegate
            {
                try { await session.ConnectAsync(options); }
                finally
                {
                    _connectInFlight = false;
                    if (_shuttingDown) session.Close();
                }
            });
            if (!_shuttingDown) _log("TCP connected to " + options.Host + ":" + options.Port + ". Log in to perform the handshake.");
        }

        private async Task SafeLogin()
        {
            GameSessionOptions options = OptionsFromUi();
            if (_session == null || !_session.IsUsable) await SafeConnect();
            if (_shuttingDown) return;
            GameSession session = _session;
            LoginResult result = await Task.Run(delegate { return session.LoginAsync(options); });
            if (_shuttingDown || IsDisposed) return;
            _lastLogin = result;
            _player.Text = result.Success ? string.Format("Player {0}  ·  {1:N0} ms", result.PlayerId, result.TotalMs) :
                result.Outcome + (result.ErrorCode == 0 ? string.Empty : "  ·  code " + result.ErrorCode) + "  " + (result.Error ?? result.Reason);
            _player.ForeColor = result.Success ? UiTheme.Success : UiTheme.Danger;
            _burst.Text = result.BurstIds == null || result.BurstIds.Count == 0 ? "No post-login burst recorded" : string.Join(", ", result.BurstIds);
            _log("Login: " + result.Outcome + "; player " + result.PlayerId);
        }

        private Task SafeKeepAlive()
        {
            GameSession session = _session;
            return Task.Run(async delegate
            {
                session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
                Frame reply = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
                _log(reply == null ? "Keepalive: no 20108 within 4 seconds." : "Keepalive: 10108 → 20108 OK.");
            });
        }

        private Task SafeVisit()
        {
            GameSession session = _session;
            long player = _lastLogin != null && _lastLogin.PlayerId > 0 ? _lastLogin.PlayerId : session.PlayerId;
            return Task.Run(async delegate
            {
                ByteWriter writer = new ByteWriter();
                writer.AddLong(player);
                writer.AddInt(0);
                session.SendFrame(MessageIds.VisitHome, writer.ToArray(), 1);
                Frame reply = await session.WaitFrameAsync(MessageIds.VisitedHomeData, 4000);
                _log(reply == null ? "Visit home: no 24113 within 4 seconds." : "Visit home: 24113 received (" + reply.Payload.Length + " B decrypted).");
            });
        }

        private Task SafeClose()
        {
            if (_session != null) _session.Close();
            _log("Session disconnected.");
            return Task.FromResult(0);
        }

        private void UpdateAccountHint()
        {
            long id;
            _accountHint.Text = string.IsNullOrEmpty(_token.Text) || (long.TryParse(_userId.Text, out id) && id <= 0)
                ? "This login will create a server account. Use an existing ID and token to reconnect."
                : "Existing account credentials. WebAPI pairing can override the game account on this IP.";
        }

        private static string ShortNonce(string value) { return string.IsNullOrEmpty(value) ? "—" : value.Substring(0, Math.Min(16, value.Length)) + "…"; }
        private static Label Status() { return new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, MinimumSize = new Size(0, 28) }; }
        private Button ActionButton(string text, Func<Task> action, string role = null)
        {
            Button button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(126, 36), Tag = role };
            button.Click += delegate { Run(action); };
            return button;
        }
        private static TableLayoutPanel FormGrid()
        {
            TableLayoutPanel grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(12), Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return grid;
        }
        private static void AddField(TableLayoutPanel grid, string title, Control value)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 10, 8), Tag = "muted" }, 0, row);
            value.Margin = new Padding(0, 4, 0, 5);
            grid.Controls.Add(value, 1, row);
        }
        private static GroupBox Card(string title, Control content, bool autoSize = true)
        {
            GroupBox card = new GroupBox { Text = title, Dock = autoSize ? DockStyle.Top : DockStyle.Fill, AutoSize = autoSize, Padding = new Padding(3, 6, 3, 3), Margin = new Padding(0, 0, 10, 0) };
            card.Controls.Add(content);
            return card;
        }
    }
}
