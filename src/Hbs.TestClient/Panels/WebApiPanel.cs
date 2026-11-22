using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.WebApi;

namespace Hbs.TestClient
{
    /// <summary>HTTP account actions, player directory and rate-limit probe.</summary>
    public class WebApiPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;
        private readonly ToolTip _tips = new ToolTip();
        private TextBox _baseUrl;
        private TextBox _username;
        private TextBox _password;
        private TextBox _output;
        private CheckBox _showPassword;
        private Label _status;
        private Label _account;
        private Button _register;
        private Button _loginBtn;
        private Button _players;
        private Button _rateProbe;
        private bool _busy;
        private WebApiClient _api;
        private long _playerId;
        private string _passToken;

        public WebApiPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;
            AutoScroll = false;
            Padding = new Padding(0);
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 370));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(8), Margin = new Padding(0, 0, 8, 0) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = new Padding(0) };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            form.Controls.Add(Heading("Endpoint & account"), 0, 0);
            _baseUrl = new TextBox { Text = "http://127.0.0.1:8088", Dock = DockStyle.Fill };
            _username = new TextBox { Text = "tester", Dock = DockStyle.Fill };
            _password = new TextBox { Text = "testpass", Dock = DockStyle.Fill, UseSystemPasswordChar = true };
            form.Controls.Add(Field("Base URL", _baseUrl), 0, 1);
            form.Controls.Add(Field("Username", _username), 0, 2);
            form.Controls.Add(Field("Password", _password), 0, 3);
            _showPassword = new CheckBox { Text = "Show password", AutoSize = true, Margin = new Padding(4, 3, 4, 8) };
            _showPassword.CheckedChanged += delegate { _password.UseSystemPasswordChar = !_showPassword.Checked; };
            form.Controls.Add(_showPassword, 0, 4);
            _account = new Label { Text = "No account selected yet", AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(4, 3, 4, 8) };
            form.Controls.Add(_account, 0, 5);
            left.Controls.Add(form, 0, 0);
            TableLayoutPanel actions = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 6, 0, 6) };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _register = ActionButton("Register account", "POST /api/register", delegate { Run(SafeRegister, "Registering account..."); });
            _loginBtn = ActionButton("Log in", "POST /api/login", delegate { Run(SafeLogin, "Logging in..."); });
            _loginBtn.Tag = "primary";
            _players = ActionButton("List players", "GET /api/players, page 1 (50 players)", delegate { Run(SafePlayers, "Loading players..."); });
            _rateProbe = ActionButton("12-login probe", "Send 12 sequential logins to check whether the target returns HTTP 429.", delegate { Run(SafeRateProbe, "Starting rate-limit probe..."); });
            Button[] buttons = { _register, _loginBtn, _players, _rateProbe };
            for (int i = 0; i < buttons.Length; i++) { buttons[i].Dock = DockStyle.Fill; actions.Controls.Add(buttons[i], i % 2, i / 2); }
            left.Controls.Add(actions, 0, 1);
            _status = new Label { Text = "Ready to send an HTTP request", AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(340, 0), Margin = new Padding(4, 4, 4, 8), Tag = "muted" };
            left.Controls.Add(_status, 0, 2);
            left.Controls.Add(new Label { Text = "WebAPI uses the URL's HTTP/HTTPS scheme. Game TCP/TLS settings are on Connection and Stress. A WebAPI login can pair the next game session from this IP.", AutoSize = true, MaximumSize = new Size(340, 0), Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(4, 8, 4, 4) }, 0, 3);
            layout.Controls.Add(left, 0, 0);
            TableLayoutPanel response = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0), Padding = new Padding(8) };
            response.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            response.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            response.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            response.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            response.Controls.Add(Heading("Responses"), 0, 0);
            FlowLayoutPanel tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            tools.Controls.Add(ActionButton("Copy", "Copy all response text", delegate { CopyOutput(); }));
            tools.Controls.Add(ActionButton("Clear", "Clear the response history", delegate { _output.Clear(); }));
            response.Controls.Add(tools, 1, 0);
            _output = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Tag = "code", Margin = new Padding(0, 8, 0, 0) };
            response.Controls.Add(_output, 0, 1);
            response.SetColumnSpan(_output, 2);
            layout.Controls.Add(response, 1, 0);
            Controls.Add(layout);
            UiTheme.Apply(this);
        }

        private static Label Heading(string text)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Tag = "heading", Margin = new Padding(3, 0, 3, 6) };
        }

        private static Control Field(string caption, Control editor)
        {
            TableLayoutPanel field = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1,
                Margin = new Padding(4, 3, 4, 5)
            };
            field.Controls.Add(new Label { Text = caption, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 5) }, 0, 0);
            editor.Margin = new Padding(0);
            field.Controls.Add(editor, 0, 1);
            return field;
        }

        private Button ActionButton(string text, string hint, EventHandler click)
        {
            Button button = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12, 6, 12, 6), Margin = new Padding(0, 0, 8, 4)
            };
            button.Click += click;
            _tips.SetToolTip(button, hint);
            return button;
        }

        public void UiTick() { }

        private async void Run(Func<Task> action, string progress)
        {
            if (_busy) return;
            SetBusy(true);
            SetStatus(progress, UiTheme.Muted);
            try { await action(); }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                SetStatus("Request failed: " + ex.Message, UiTheme.Danger);
                _log("webapi error: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (!IsDisposed && !Disposing) SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UseWaitCursor = busy;
            _baseUrl.Enabled = _username.Enabled = _password.Enabled = _showPassword.Enabled = !busy;
            _register.Enabled = _loginBtn.Enabled = _players.Enabled = _rateProbe.Enabled = !busy;
        }

        private void SetStatus(string text, Color color)
        {
            if (IsDisposed || Disposing) return;
            _status.Text = text;
            _status.ForeColor = color;
        }

        private WebApiClient Api()
        {
            string url = _baseUrl.Text.Trim();
            if (_api == null || _api.BaseUrl != url)
                _api = new WebApiClient(WebApiOptions.CreateDefault(url));
            return _api;
        }

        private void Show(WebApiResult result, string what)
        {
            if (IsDisposed || Disposing) return;
            string outcome = result.Error != null ? "Request error: " + result.Error
                : "HTTP " + result.Status + (result.RateLimited ? " (rate limited)" : "");
            string summary = what + " - " + outcome + " - " + result.ElapsedMs.ToString("0") + " ms";
            SetStatus(summary, result.Ok ? UiTheme.Success : result.RateLimited ? UiTheme.Muted : UiTheme.Danger);
            _log("webapi " + summary);
            string body = result.Json != null ? FormatJson(MiniJson.Serialize(result.Json)) : result.Body ?? "(no body)";
            _output.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + summary
                + Environment.NewLine + body + Environment.NewLine + Environment.NewLine);
            if (_output.TextLength > 400000)
            {
                _output.Text = _output.Text.Substring(_output.TextLength - 200000);
                _output.SelectionStart = _output.TextLength;
                _output.ScrollToCaret();
            }
        }

        private void ShowAccount(WebApiResult result)
        {
            if (IsDisposed || Disposing || !result.Ok || result.Json == null) return;
            _playerId = MiniJson.GetLong(result.Json, "playerId");
            _passToken = MiniJson.GetString(result.Json, "passToken");
            _account.Text = "Authenticated player: " + _playerId;
        }

        private async Task SafeRegister()
        {
            WebApiClient api = Api();
            string username = _username.Text.Trim();
            string password = _password.Text;
            WebApiResult result = await Task.Run(delegate { return api.RegisterAsync(username, password); });
            Show(result, "Register " + username);
            ShowAccount(result);
            if (!IsDisposed && result.Ok)
                _log("registered playerId=" + _playerId + " - the next GAME login from this IP will be paired to it");
        }

        private async Task SafeLogin()
        {
            WebApiClient api = Api();
            string username = _username.Text.Trim();
            string password = _password.Text;
            WebApiResult result = await Task.Run(delegate { return api.LoginAsync(username, password); });
            Show(result, "Login " + username);
            ShowAccount(result);
        }

        private async Task SafePlayers()
        {
            WebApiClient api = Api();
            WebApiResult result = await Task.Run(delegate { return api.PlayersAsync(1, 50); });
            Show(result, "Players / page 1");
        }

        private async Task SafeRateProbe()
        {
            WebApiClient api = Api();
            string username = _username.Text.Trim();
            string password = _password.Text;
            int limited = 0;
            int errors = 0;
            for (int i = 0; i < 12; i++)
            {
                if (IsDisposed || Disposing) return;
                SetStatus("Rate-limit probe: request " + (i + 1) + " of 12...", UiTheme.Muted);
                WebApiResult result = await Task.Run(delegate { return api.LoginAsync(username, password); });
                if (result.RateLimited) limited++;
                if (result.Error != null) errors++;
                Show(result, "Probe " + (i + 1) + "/12");
            }
            string summary = "Probe complete: " + limited + "/12 rate limited, " + errors + " transport errors";
            if (limited == 0 && errors == 0) summary += " - no HTTP 429 observed";
            SetStatus(summary, errors > 0 ? UiTheme.Danger : limited > 0 ? UiTheme.Success : UiTheme.Muted);
            if (!IsDisposed && !Disposing) _log(summary + " (server policy: 10 requests/min/IP; earlier requests also count)");
        }

        private void CopyOutput()
        {
            if (_output.TextLength == 0) return;
            try { Clipboard.SetText(_output.Text); }
            catch (Exception ex) { SetStatus("Could not copy: " + ex.Message, UiTheme.Danger); }
        }

        private static string FormatJson(string json)
        {
            StringBuilder result = new StringBuilder();
            bool quoted = false;
            bool escaped = false;
            int depth = 0;
            foreach (char ch in json)
            {
                if (quoted)
                {
                    result.Append(ch);
                    if (escaped) escaped = false;
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') quoted = false;
                    continue;
                }
                if (ch == '"') { quoted = true; result.Append(ch); }
                else if (ch == '{' || ch == '[')
                {
                    result.Append(ch).AppendLine();
                    depth++;
                    result.Append(' ', depth * 2);
                }
                else if (ch == '}' || ch == ']')
                {
                    depth = Math.Max(0, depth - 1);
                    result.AppendLine().Append(' ', depth * 2).Append(ch);
                }
                else if (ch == ',') result.Append(ch).AppendLine().Append(' ', depth * 2);
                else if (ch == ':') result.Append(": ");
                else if (!char.IsWhiteSpace(ch)) result.Append(ch);
            }
            return result.ToString();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
