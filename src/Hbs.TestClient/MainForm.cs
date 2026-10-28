using System;
using System.Drawing;
using System.Windows.Forms;
using Hbs.Core.Game;

namespace Hbs.TestClient
{
    /// <summary>A panel that wants the shared 500 ms UI tick (status refreshes).</summary>
    internal interface IUiTick
    {
        void UiTick();
    }

    public class MainForm : Form
    {
        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly TextBox _log = new TextBox
        {
            Dock = DockStyle.Bottom,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Height = 150,
            BackColor = Color.FromArgb(16, 16, 22),
            ForeColor = Color.FromArgb(185, 220, 185),
            Font = new Font(FontFamily.GenericMonospace, 8.5f)
        };
        private readonly Timer _uiTimer = new Timer { Interval = 500 };

        private readonly ConnectionPanel _connection;
        private readonly WebApiPanel _webApi;
        private readonly MessageBuilderPanel _builder;
        private readonly StressPanel _stress;
        private readonly QuirksPanel _quirks;

        public MainForm()
        {
            Text = "HBS Test Client — Boom Beach private-server protocol & load tool";
            Font = new Font("Segoe UI", 9f);
            Size = new Size(1120, 780);
            MinimumSize = new Size(940, 640);
            StartPosition = FormStartPosition.CenterScreen;

            Action<string> log = LogLine;
            _connection = new ConnectionPanel(log) { Dock = DockStyle.Fill };
            _webApi = new WebApiPanel(log) { Dock = DockStyle.Fill };
            _builder = new MessageBuilderPanel(log, delegate { return _connection.Session; }) { Dock = DockStyle.Fill };
            _stress = new StressPanel(log) { Dock = DockStyle.Fill };
            _quirks = new QuirksPanel(log) { Dock = DockStyle.Fill };

            _tabs.TabPages.Add(MakeTab("Connection", _connection));
            _tabs.TabPages.Add(MakeTab("WebAPI", _webApi));
            _tabs.TabPages.Add(MakeTab("Builder", _builder));
            _tabs.TabPages.Add(MakeTab("Stress", _stress));
            _tabs.TabPages.Add(MakeTab("Quirks", _quirks));

            Controls.Add(_tabs);
            Controls.Add(_log);

            _uiTimer.Tick += delegate
            {
                UiTick(_connection);
                UiTick(_webApi);
                UiTick(_builder);
                UiTick(_stress);
            };
            _uiTimer.Start();

            FormClosing += delegate
            {
                _uiTimer.Stop();
                _connection.Shutdown();
                _stress.Shutdown();
            };

            LogLine("HBS test client ready. Everything on these tabs talks to a Boom Beach");
            LogLine("private server: game socket (TCP 9339, Supercell framing + NaCl crypto)");
            LogLine("and WebAPI (HTTP 8088 JSON). See the Quirks tab for server behaviours");
            LogLine("this tool knows about — and exploits.");
        }

        private static TabPage MakeTab(string title, Control content)
        {
            TabPage page = new TabPage(title);
            Panel root = new Panel { Dock = DockStyle.Fill };
            TextBox help = new TextBox
            {
                Dock = DockStyle.Top,
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(26, 24, 14),
                ForeColor = Color.FromArgb(235, 220, 160),
                Font = new Font(FontFamily.GenericMonospace, 9f),
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                TabStop = false,
                Text = TabHelp(title),
                Height = 78
            };
            // added last => docked first => the help strip sits above the panel
            root.Controls.Add(content);
            root.Controls.Add(help);
            page.Controls.Add(root);
            return page;
        }

        /// <summary>Per-tab usage note shown as a yellow strip at the top of each page.</summary>
        private static string TabHelp(string tab)
        {
            switch (tab)
            {
                case "Connection":
                    return "WHAT: step through a real game-socket login by hand (TCP 9339, Supercell framing + NaCl crypto). " +
                        "HOW: press Connect (10100), then Login (10101), then optional KeepAlive (10108) / Visit home (14113) — each shows the decrypted reply. " +
                        "UserID/UserToken/Minor version are editable: empty token = server CREATES a new account; wrong Minor version = version-gate rejection (boxed 20103). " +
                        "The status strip shows the live session state and nonce counters.";
                case "WebAPI":
                    return "WHAT: the server's HTTP side (port 8088, JSON). " +
                        "HOW: Register (POST /api/register) FIRST so a valid token exists, then Login (POST /api/login), then Players (GET /api/players). " +
                        "The Rate-limit probe fires 12 rapid logins: the server allows 10 logins/min/IP, so shots 11-12 should draw 429 — that is the probe PASSING, not failing.";
                case "Builder":
                    return "WHAT: craft any protocol message by hand. " +
                        "HOW: pick a template (10100/10101/10108/14101/14102/14113/Custom), edit fields, watch the live hex preview update. " +
                        "'Send' encrypts with the live session from the Connection tab (log in there first). 'Send as raw bytes' bypasses crypto — for framing probes (drain-point discard eats stray bytes). " +
                        "'Send + wait' catches whatever reply arrives within 3 s. Read the Quirks tab first — it tells you what each probe should trigger.";
                case "Stress":
                    return "WHAT: mass/stress load with the same engine as the CLI harness. " +
                        "GAME side: Sessions (N) full crypto logins at a ramp rate with a Max-concurrent cap; Hold seconds / KeepAlive keep connections OPEN to fill the server pool. " +
                        "WEB side: paced HTTP load against 8088; 429s are counted separately (limiter is 10 logins/min/IP). " +
                        "Fixed credentials by default (no accounts created); tick 'Create an account per session' for a realistic mass-join. " +
                        "'Hung' in the results = TCP accepted but never answered = server accept-pool (MaxOnlinePlayers+1) is FULL — that is your capacity ceiling, not a bug. " +
                        "Every run exports a per-session CSV (path is shown in the log below).";
                case "Quirks":
                    return "WHAT: read-only field guide — every verified server behaviour this client exploits, each with the probe that reproduces it. " +
                        "Covers framing (drain-point discard, 2048-byte SAEA buffer), login crypto (box nonces, +2-per-frame nonce stepping, encrypted 20103) and implementation oddities (verify_16 checks 15 of 16 MAC bytes). " +
                        "Read before using Builder so you know what reaction to expect.";
                default:
                    return "";
            }
        }

        private static void UiTick(Control c)
        {
            IUiTick sink = c as IUiTick;
            if (sink != null)
            {
                sink.UiTick();
            }
        }

        /// <summary>Thread-safe: appends a timestamped line to the shared log, trimming old lines.</summary>
        public void LogLine(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke((MethodInvoker)delegate { LogLine(line); });
                }
                catch (ObjectDisposedException)
                {
                }
                return;
            }
            string stamp = DateTime.Now.ToString("HH:mm:ss.fff");
            _log.AppendText("[" + stamp + "] " + line + Environment.NewLine);
            if (_log.TextLength > 400000)
            {
                _log.Text = _log.Text.Substring(_log.TextLength - 200000);
            }
        }
    }
}
