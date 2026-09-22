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
            page.Controls.Add(content);
            return page;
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
