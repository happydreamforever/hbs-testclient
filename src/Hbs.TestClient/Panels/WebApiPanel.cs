using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.WebApi;

namespace Hbs.TestClient
{
    /// <summary>
    /// The HTTP side: register/login (which also seeds the server's IP-pairing
    /// cache — the next game login from this machine gets paired to that
    /// account), directory queries and a rate-limit probe.
    /// </summary>
    public class WebApiPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;

        private TextBox _baseUrl;
        private TextBox _username;
        private TextBox _password;
        private TextBox _output;
        private Button _register;
        private Button _loginBtn;
        private Button _players;
        private Button _rateProbe;

        private WebApiClient _api;
        private long _playerId;
        private string _passToken;
        private string _lastSummary = "-";

        public WebApiPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;

            TableLayoutPanel top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 140, ColumnCount = 4, Padding = new Padding(10) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            int row = 0;
            top.Controls.Add(new Label { Text = "Base URL", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, row);
            _baseUrl = new TextBox { Text = "http://127.0.0.1:8088", Dock = DockStyle.Fill };
            top.Controls.Add(_baseUrl, 1, row);
            top.SetColumnSpan(_baseUrl, 3);

            row++;
            top.Controls.Add(new Label { Text = "Username", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, row);
            _username = new TextBox { Text = "tester", Dock = DockStyle.Fill };
            top.Controls.Add(_username, 1, row);
            top.Controls.Add(new Label { Text = "Password", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 2, row);
            _password = new TextBox { Text = "testpass", Dock = DockStyle.Fill };
            top.Controls.Add(_password, 3, row);

            row++;
            TableLayoutPanel buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
            for (int i = 0; i < 4; i++)
            {
                buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            }
            _register = new Button { Text = "Register (POST /api/register)", Dock = DockStyle.Fill };
            _loginBtn = new Button { Text = "Login (POST /api/login)", Dock = DockStyle.Fill };
            _players = new Button { Text = "Players (GET /api/players)", Dock = DockStyle.Fill };
            _rateProbe = new Button { Text = "Rate-limit probe (12 logins)", Dock = DockStyle.Fill };
            _register.Click += delegate { Run(SafeRegister); };
            _loginBtn.Click += delegate { Run(SafeLogin); };
            _players.Click += delegate { Run(SafePlayers); };
            _rateProbe.Click += delegate { Run(SafeRateProbe); };
            buttons.Controls.Add(_register, 0, 0);
            buttons.Controls.Add(_loginBtn, 1, 0);
            buttons.Controls.Add(_players, 2, 0);
            buttons.Controls.Add(_rateProbe, 3, 0);
            top.Controls.Add(buttons, 0, row);
            top.SetColumnSpan(buttons, 4);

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

            Controls.Add(_output);
            Controls.Add(top);
        }

        public void UiTick()
        {
        }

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
                    _log("webapi error: " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        private WebApiClient Api()
        {
            if (_api == null || _api.BaseUrl != _baseUrl.Text.Trim())
            {
                _api = new WebApiClient(WebApiOptions.CreateDefault(_baseUrl.Text.Trim()));
            }
            return _api;
        }

        private void Show(WebApiResult r, string what)
        {
            _lastSummary = what + ": HTTP " + r.Status + (r.RateLimited ? " (RATE LIMITED)" : "");
            _log("webapi " + _lastSummary);
            List<string> lines = new List<string> { "== " + what + " → HTTP " + r.Status + (r.RateLimited ? "  [429 rate-limited]" : "") };
            if (r.Json != null)
            {
                lines.Add(MiniJson.Serialize(r.Json).Replace(",", ",\r\n"));
            }
            else
            {
                lines.Add(r.Body == null ? "(no body)" : r.Body);
            }
            _output.AppendText(string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine + Environment.NewLine);
        }

        private async Task SafeRegister()
        {
            WebApiResult r = await Api().RegisterAsync(_username.Text.Trim(), _password.Text);
            Show(r, "register " + _username.Text.Trim());
            if (r.Json != null)
            {
                _playerId = MiniJson.GetLong(r.Json, "playerId");
                _passToken = MiniJson.GetString(r.Json, "passToken");
                _log("registered playerId=" + _playerId + " — the next GAME login from this IP will be paired to it");
            }
        }

        private async Task SafeLogin()
        {
            WebApiResult r = await Api().LoginAsync(_username.Text.Trim(), _password.Text);
            Show(r, "login " + _username.Text.Trim());
            if (r.Json != null && r.Ok)
            {
                _playerId = MiniJson.GetLong(r.Json, "playerId");
                _passToken = MiniJson.GetString(r.Json, "passToken");
            }
        }

        private async Task SafePlayers()
        {
            WebApiResult r = await Api().PlayersAsync(1, 50);
            Show(r, "players page 1");
        }

        private async Task SafeRateProbe()
        {
            // The server allows 10 requests / minute / IP. Fire 12 quick logins
            // and show where the 429 wall starts (it counts separately in the
            // harness summaries).
            int limited = 0;
            for (int i = 0; i < 12; i++)
            {
                WebApiResult r = await Api().LoginAsync(_username.Text.Trim(), _password.Text);
                if (r.RateLimited)
                {
                    limited++;
                }
                Show(r, "probe #" + (i + 1));
            }
            _log("rate probe done: " + limited + "/12 were rate-limited (limit is 10/min/IP)");
        }
    }
}
