using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Game;
using Hbs.Core.Protocol;
using Hbs.Core.Text;

namespace Hbs.TestClient
{
    /// <summary>
    /// Hand-craft any client message: pick a template (10100/10101/10108/14101/
    /// 14102/14113/Custom), edit the fields, watch the live hex preview, then send
    /// it on the Connection tab's session — either through the session's normal
    /// send path (auto SecretBox when logged in) or as raw bytes.
    /// </summary>
    public class MessageBuilderPanel : Panel, IUiTick
    {
        private static readonly int[] CommonReplyIds =
        {
            20100, 20101, 20103, 20104, 20108, 20171,
            24101, 24113, 24130, 24166, 24311, 24351, 24352, 24353, 24411
        };

        private readonly Action<string> _log;
        private readonly Func<GameSession> _session;

        private ComboBox _templates;
        private TextBox _idBox;
        private TextBox _versionBox;
        private TableLayoutPanel _fields;
        private TextBox _preview;
        private Label _lastInfo;

        private List<MessageTemplate> _builtins;
        private MessageTemplate _current;

        public MessageBuilderPanel(Action<string> log, Func<GameSession> session)
        {
            _log = log;
            _session = session;
            DoubleBuffered = true;

            TableLayoutPanel top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 6, Padding = new Padding(10, 10, 10, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 15));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));

            _builtins = TemplateFactory.CreateBuiltins();
            _templates = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            foreach (MessageTemplate t in _builtins)
            {
                _templates.Items.Add(t.Name + "  (" + t.Identifier + ")");
            }
            _templates.SelectedIndex = 0;
            _templates.SelectedIndexChanged += delegate { LoadTemplate(_templates.SelectedIndex); };
            top.Controls.Add(new Label { Text = "Template", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 0, 0);
            top.Controls.Add(_templates, 1, 0);
            top.Controls.Add(new Label { Text = "ID", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 2, 0);
            _idBox = new TextBox { Dock = DockStyle.Fill };
            top.Controls.Add(_idBox, 3, 0);
            top.Controls.Add(new Label { Text = "Version", TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Fill }, 4, 0);
            _versionBox = new TextBox { Dock = DockStyle.Fill };
            top.Controls.Add(_versionBox, 5, 0);

            TableLayoutPanel buttons = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 4, Padding = new Padding(10, 4, 10, 4) };
            for (int i = 0; i < 4; i++)
            {
                buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            }
            buttons.Controls.Add(MakeButton("Send (auto SecretBox when logged in)", delegate { Run(SafeSend); }), 0, 0);
            buttons.Controls.Add(MakeButton("Send as raw bytes", delegate { Run(SafeSendRaw); }), 1, 0);
            buttons.Controls.Add(MakeButton("Send + wait for any reply (3 s)", delegate { Run(SafeSendAndWait); }), 2, 0);
            buttons.Controls.Add(MakeButton("Reset fields", delegate { LoadTemplate(_templates.SelectedIndex); }), 3, 0);

            _lastInfo = new Label { Text = "-", Dock = DockStyle.Top, Height = 20, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };

            _fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(10) };
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _preview = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 130,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = Color.FromArgb(16, 16, 22),
                ForeColor = Color.FromArgb(170, 190, 230),
                Font = new Font(FontFamily.GenericMonospace, 8.5f)
            };

            Controls.Add(_fields);
            Controls.Add(_lastInfo);
            Controls.Add(buttons);
            Controls.Add(top);
            Controls.Add(_preview);

            _idBox.TextChanged += delegate { UpdatePreview(); };
            _versionBox.TextChanged += delegate { UpdatePreview(); };
            LoadTemplate(0);
        }

        public void UiTick()
        {
        }

        private static Button MakeButton(string text, EventHandler onClick)
        {
            Button b = new Button { Text = text, Dock = DockStyle.Fill };
            b.Click += onClick;
            return b;
        }

        // ------------------------------------------------------------------ template loading

        private void LoadTemplate(int index)
        {
            if (index < 0 || index >= _builtins.Count)
            {
                return;
            }
            _current = _builtins[index];
            _idBox.Text = _current.Identifier.ToString();
            _versionBox.Text = _current.Version.ToString();
            BuildFieldRows();
            UpdatePreview();
        }

        /// <summary>Rebuilds the editor rows; TextChanged writes straight into MessageField.TextValue.</summary>
        private void BuildFieldRows()
        {
            _fields.SuspendLayout();
            _fields.Controls.Clear();
            _fields.RowStyles.Clear();
            _fields.RowCount = 0;
            foreach (MessageField field in _current.Fields)
            {
                int row = _fields.RowCount;
                _fields.RowCount = row + 1;
                _fields.RowStyles.Add(new RowStyle(field.Type == FieldType.Commands ? SizeType.Absolute : SizeType.AutoSize, field.Type == FieldType.Commands ? 70 : 30));
                _fields.Controls.Add(new Label
                {
                    Text = field.Name + "\n[" + field.Type + "]",
                    TextAlign = ContentAlignment.MiddleRight,
                    Dock = DockStyle.Fill,
                    AutoEllipsis = true
                }, 0, row);
                TextBox box = new TextBox { Text = field.TextValue, Dock = DockStyle.Fill, Multiline = field.Type == FieldType.Commands };
                if (field.Type == FieldType.Commands)
                {
                    box.ScrollBars = ScrollBars.Vertical;
                    box.Font = new Font(FontFamily.GenericMonospace, 8.5f);
                }
                box.TextChanged += MakeFieldSync(field, box);
                _fields.Controls.Add(box, 1, row);
            }
            _fields.ResumeLayout();
        }

        private EventHandler MakeFieldSync(MessageField field, TextBox box)
        {
            return delegate
            {
                field.TextValue = box.Text;
                UpdatePreview();
            };
        }

        // ------------------------------------------------------------------ preview + send

        private int CurrentId()
        {
            return MessageField.ParseInt(_idBox.Text);
        }

        private int CurrentVersion()
        {
            return MessageField.ParseInt(_versionBox.Text);
        }

        private byte[] TryEncodePayload(out string error)
        {
            error = null;
            try
            {
                return _current.EncodePayload();
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private void UpdatePreview()
        {
            // Identifier is immutable on the template; the edited id/version are
            // read from the boxes everywhere (Snapshot folds them into a clone).
            string error;
            byte[] payload = TryEncodePayload(out error);
            StringBuilder sb = new StringBuilder();
            if (payload == null)
            {
                sb.Append("ENCODE ERROR: ").Append(error);
                _lastInfo.Text = "encode error: " + error;
            }
            else
            {
                byte[] frame = FrameCodec.Encode(CurrentId(), payload, CurrentVersion());
                sb.AppendLine("payload " + payload.Length + " B   frame " + frame.Length + " B   (7 B header: u16 id | u24 len | u16 version)");
                string hex = HexDump.ToHex(payload);
                const int maxHex = 1200;
                sb.Append(hex.Length > maxHex ? hex.Substring(0, maxHex) + " …" : hex);
                _lastInfo.Text = "payload " + payload.Length + " B, frame " + frame.Length + " B";
            }
            _preview.Text = sb.ToString();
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
                    _log("builder error: " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        private MessageTemplate Snapshot()
        {
            // clone so the Send path encodes exactly what the user sees now
            return new MessageTemplate(CurrentId(), _current.Name, CurrentVersion(), _current.Fields);
        }

        private async Task SafeSend()
        {
            GameSession s = _session();
            if (s == null || !s.IsUsable)
            {
                _log("no usable session — Connect+Login on the Connection tab first");
                return;
            }
            MessageTemplate t = Snapshot();
            byte[] payload = t.EncodePayload();
            s.SendFrame(t.Identifier, payload, t.Version);
            _log("builder sent " + t.Name + " id=" + t.Identifier + " (" + payload.Length + "B)"
                + (s.State == SessionState.Logged ? " SecretBoxed" : " plaintext"));
            await Task.FromResult(0);
        }

        private async Task SafeSendRaw()
        {
            GameSession s = _session();
            if (s == null || !s.IsUsable)
            {
                _log("no usable session — Connect+Login on the Connection tab first");
                return;
            }
            MessageTemplate t = Snapshot();
            byte[] wire = t.EncodeFrame();
            s.SendRaw(wire);
            _log("builder sent " + t.Name + " id=" + t.Identifier + " as " + wire.Length + "B RAW bytes (no crypto applied)");
            await Task.FromResult(0);
        }

        private async Task SafeSendAndWait()
        {
            GameSession s = _session();
            if (s == null || !s.IsUsable)
            {
                _log("no usable session — Connect+Login on the Connection tab first");
                return;
            }
            MessageTemplate t = Snapshot();
            byte[] payload = t.EncodePayload();
            s.SendFrame(t.Identifier, payload, t.Version);
            _log("builder sent " + t.Name + " id=" + t.Identifier + "; waiting for any common reply…");
            Frame reply = await s.WaitAnyFrameAsync(CommonReplyIds, 3000);
            if (reply == null)
            {
                _log("no reply within 3 s (check the shared log — the frame may still have arrived)");
            }
            else
            {
                _log("reply: " + reply.Id + " (" + reply.Payload.Length + "B decrypted, version " + reply.Version + ")");
            }
        }
    }
}
