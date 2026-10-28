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
    /// <summary>Editable protocol templates and previews using the Connection tab's session.</summary>
    public class MessageBuilderPanel : Panel, IUiTick
    {
        private static readonly int[] CommonReplyIds =
        {
            20100, 20101, 20103, 20104, 20108, 20171,
            24101, 24113, 24130, 24166, 24311, 24351, 24352, 24353, 24411
        };

        private readonly Action<string> _log;
        private readonly Func<GameSession> _session;
        private readonly ToolTip _tips = new ToolTip();
        private ComboBox _templates;
        private ComboBox _previewKind;
        private TextBox _idBox;
        private TextBox _versionBox;
        private TableLayoutPanel _fields;
        private TextBox _preview;
        private Label _lastInfo;
        private Label _sessionInfo;
        private Label _actionStatus;
        private Button _send;
        private Button _sendRaw;
        private Button _sendWait;
        private Button _reset;
        private List<MessageTemplate> _builtins;
        private MessageTemplate _current;
        private bool _busy;
        private bool _loading;
        private bool _encodeValid;

        public MessageBuilderPanel(Action<string> log, Func<GameSession> session)
        {
            _log = log;
            _session = session;
            DoubleBuffered = true;
            AutoScroll = true;
            AutoScrollMinSize = new Size(0, 400);
            Padding = new Padding(12);

            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            TableLayoutPanel header = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3,
                Padding = new Padding(12), Margin = new Padding(0, 0, 0, 8)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
            _builtins = TemplateFactory.CreateBuiltins();
            _templates = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            foreach (MessageTemplate template in _builtins)
                _templates.Items.Add(template.Name + "  (" + template.Identifier + ")");
            _idBox = new TextBox { Dock = DockStyle.Fill };
            _versionBox = new TextBox { Dock = DockStyle.Fill };
            header.Controls.Add(Field("Message template", _templates), 0, 0);
            header.Controls.Add(Field("Message ID", _idBox), 1, 0);
            header.Controls.Add(Field("Version", _versionBox), 2, 0);
            _sessionInfo = new Label
            {
                Text = "Connect on the Connection tab to enable sending", Dock = DockStyle.Fill,
                AutoSize = true, Tag = "muted", Margin = new Padding(4, 8, 4, 0)
            };
            header.Controls.Add(_sessionInfo, 0, 1);
            header.SetColumnSpan(_sessionInfo, 3);
            layout.Controls.Add(header, 0, 0);

            FlowLayoutPanel actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            _send = ActionButton("Send message", "Uses normal session encryption when logged in.", delegate { Run(SafeSend, "Sending message..."); });
            _send.Tag = "primary";
            _sendWait = ActionButton("Send & wait 3 s", "Send normally, then wait for any common server reply.", delegate { Run(SafeSendAndWait, "Sending and waiting for a reply..."); });
            _sendRaw = ActionButton("Send raw frame", "Sends the displayed plaintext frame without applying session crypto.", delegate { Run(SafeSendRaw, "Sending raw frame..."); });
            _sendRaw.Tag = "danger";
            _reset = ActionButton("Reset fields", "Restore this template's original field values, ID and version.", delegate { ResetTemplate(); });
            actions.Controls.AddRange(new Control[] { _send, _sendWait, _sendRaw, _reset });
            layout.Controls.Add(actions, 0, 1);
            _actionStatus = new Label
            {
                Text = "No messages sent yet", Dock = DockStyle.Fill, AutoSize = true,
                Tag = "muted", Margin = new Padding(4, 0, 4, 8)
            };
            layout.Controls.Add(_actionStatus, 0, 2);

            SplitContainer editor = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
                Size = new Size(700, 360), SplitterWidth = 7,
                Panel1MinSize = 80, Panel2MinSize = 90, SplitterDistance = 190
            };
            TableLayoutPanel fieldCard = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2, Padding = new Padding(8)
            };
            fieldCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fieldCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fieldCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fieldCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            fieldCard.Controls.Add(Heading("Message fields"), 0, 0);
            _lastInfo = new Label
            {
                Dock = DockStyle.Fill, AutoSize = true, Tag = "muted",
                TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(8, 0, 0, 6)
            };
            fieldCard.Controls.Add(_lastInfo, 1, 0);
            Panel fieldScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0) };
            _fields = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, Padding = new Padding(0, 4, 0, 6)
            };
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
            fieldScroll.Controls.Add(_fields);
            fieldCard.Controls.Add(fieldScroll, 0, 1);
            fieldCard.SetColumnSpan(fieldScroll, 2);
            editor.Panel1.Controls.Add(fieldCard);

            TableLayoutPanel previewCard = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2,
                Padding = new Padding(8)
            };
            previewCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            previewCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            previewCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            previewCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            previewCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            previewCard.Controls.Add(Heading("Live byte preview"), 0, 0);
            _previewKind = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Width = 160,
                Anchor = AnchorStyles.Top | AnchorStyles.Right, Margin = new Padding(4, 0, 8, 4)
            };
            _previewKind.Items.AddRange(new object[] { "Payload", "Plaintext frame" });
            _previewKind.SelectedIndex = 0;
            _tips.SetToolTip(_previewKind, "The preview shows bytes before any session encryption is applied.");
            previewCard.Controls.Add(_previewKind, 1, 0);
            previewCard.Controls.Add(ActionButton("Copy preview", "Copy the displayed preview text", delegate { CopyPreview(); }), 2, 0);
            _preview = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Both, WordWrap = false, Tag = "code", Margin = new Padding(0)
            };
            previewCard.Controls.Add(_preview, 0, 1);
            previewCard.SetColumnSpan(_preview, 3);
            editor.Panel2.Controls.Add(previewCard);
            layout.Controls.Add(editor, 0, 3);
            Controls.Add(layout);

            _templates.SelectedIndexChanged += delegate { LoadTemplate(_templates.SelectedIndex); };
            _idBox.TextChanged += delegate { UpdatePreview(); };
            _versionBox.TextChanged += delegate { UpdatePreview(); };
            _previewKind.SelectedIndexChanged += delegate { UpdatePreview(); };
            UiTheme.Apply(this);
            _templates.SelectedIndex = 0;
            UiTick();
        }

        private static Label Heading(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, AutoSize = true, Tag = "heading", Margin = new Padding(0, 0, 0, 6) };
        }

        private static Control Field(string caption, Control editor)
        {
            TableLayoutPanel field = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(4, 0, 4, 0) };
            field.Controls.Add(new Label { Text = caption, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 5) }, 0, 0);
            editor.Margin = new Padding(0);
            field.Controls.Add(editor, 0, 1);
            return field;
        }

        private Button ActionButton(string text, string hint, EventHandler onClick)
        {
            Button button = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12, 6, 12, 6), Margin = new Padding(0, 0, 8, 4)
            };
            button.Click += onClick;
            _tips.SetToolTip(button, hint);
            return button;
        }

        public void UiTick()
        {
            if (IsDisposed || Disposing) return;
            GameSession session = _session();
            bool usable = session != null && session.IsUsable;
            _sessionInfo.Text = usable
                ? "Connection: " + session.State + (session.State == SessionState.Logged ? " - normal sends use SecretBox" : " - normal sends are plaintext")
                : "Connect on the Connection tab to enable sending";
            _sessionInfo.ForeColor = usable ? UiTheme.Success : UiTheme.Muted;
            _lastInfo.ForeColor = _encodeValid ? UiTheme.Success : UiTheme.Danger;
            bool canSend = usable && _encodeValid && !_busy;
            _send.Enabled = _sendRaw.Enabled = _sendWait.Enabled = canSend;
        }

        private void LoadTemplate(int index)
        {
            if (index < 0 || index >= _builtins.Count) return;
            _loading = true;
            try
            {
                _current = _builtins[index];
                _idBox.Text = _current.Identifier.ToString();
                _versionBox.Text = _current.Version.ToString();
                BuildFieldRows();
            }
            finally { _loading = false; }
            UpdatePreview();
        }

        private void ResetTemplate()
        {
            int index = _templates.SelectedIndex;
            if (index < 0) return;
            _builtins[index] = TemplateFactory.CreateBuiltins()[index];
            LoadTemplate(index);
            SetActionStatus("Template defaults restored", UiTheme.Muted);
        }

        private void BuildFieldRows()
        {
            _fields.SuspendLayout();
            foreach (Control control in _fields.Controls.Cast<Control>().ToArray()) control.Dispose();
            _fields.Controls.Clear();
            _fields.RowStyles.Clear();
            _fields.RowCount = 0;
            foreach (MessageField field in _current.Fields)
            {
                int row = _fields.RowCount++;
                _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                Label caption = new Label
                {
                    Text = field.Name + Environment.NewLine + "[" + field.Type + "]",
                    AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(0, 7, 12, 7)
                };
                TextBox box = new TextBox { Text = field.TextValue, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 8) };
                if (field.Type == FieldType.Commands || field.Type == FieldType.ByteArrayHex)
                {
                    box.Multiline = true;
                    box.Height = field.Type == FieldType.Commands ? 88 : 62;
                    box.ScrollBars = ScrollBars.Vertical;
                    box.Tag = "code";
                    _tips.SetToolTip(box, field.Type == FieldType.Commands
                        ? "One command per line: command ID, hexadecimal body. The count is calculated automatically."
                        : "Hexadecimal bytes; spaces and dashes are accepted.");
                }
                MessageField capturedField = field;
                TextBox capturedBox = box;
                box.TextChanged += delegate { capturedField.TextValue = capturedBox.Text; UpdatePreview(); };
                _fields.Controls.Add(caption, 0, row);
                _fields.Controls.Add(box, 1, row);
            }
            if (_current.Fields.Count == 0)
            {
                Label empty = new Label { Text = "This message has no payload fields.", AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(0, 8, 0, 8) };
                _fields.Controls.Add(empty, 0, 0);
                _fields.SetColumnSpan(empty, 2);
            }
            UiTheme.Apply(_fields);
            _fields.ResumeLayout(true);
        }

        private int CurrentId() { return HeaderValue(_idBox.Text, "Message ID"); }
        private int CurrentVersion() { return HeaderValue(_versionBox.Text, "Version"); }

        private static int HeaderValue(string text, string name)
        {
            long value = MessageField.ParseLong(text);
            if (value < 0 || value > ushort.MaxValue)
                throw new FormatException(name + " must be between 0 and 65535.");
            return (int)value;
        }

        private MessageTemplate Snapshot()
        {
            List<MessageField> fields = _current.Fields.Select(field =>
                new MessageField(field.Name, field.Type, field.TextValue)).ToList();
            return new MessageTemplate(CurrentId(), _current.Name, CurrentVersion(), fields);
        }

        private void UpdatePreview()
        {
            if (_loading || _current == null || IsDisposed || Disposing) return;
            try
            {
                MessageTemplate template = Snapshot();
                byte[] payload = template.EncodePayload();
                if (payload.Length > 0xFFFFFF) throw new FormatException("Payload exceeds the 24-bit frame length.");
                byte[] frame = FrameCodec.Encode(template.Identifier, payload, template.Version);
                byte[] displayed = _previewKind.SelectedIndex == 1 ? frame : payload;
                string hex = HexDump.ToHex(displayed);
                const int maxHex = 12000;
                StringBuilder text = new StringBuilder();
                text.AppendLine("ID " + template.Identifier + " | version " + template.Version + " | payload " + payload.Length + " B | frame " + frame.Length + " B");
                text.Append(hex.Length > maxHex ? hex.Substring(0, maxHex) + " ... (preview truncated)" : hex);
                _preview.Text = text.ToString();
                _lastInfo.Text = "Valid payload - " + payload.Length + " B payload / " + frame.Length + " B plaintext frame";
                _lastInfo.ForeColor = UiTheme.Success;
                _encodeValid = true;
            }
            catch (Exception ex)
            {
                _preview.Text = "Encode error: " + ex.Message;
                _lastInfo.Text = "Correct the fields to enable sending";
                _lastInfo.ForeColor = UiTheme.Danger;
                _encodeValid = false;
            }
            UiTick();
        }

        private async void Run(Func<Task> action, string progress)
        {
            if (_busy) return;
            SetBusy(true);
            SetActionStatus(progress, UiTheme.Muted);
            try { await action(); }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                SetActionStatus("Send failed: " + ex.Message, UiTheme.Danger);
                _log("builder error: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (!IsDisposed && !Disposing) SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _templates.Enabled = _idBox.Enabled = _versionBox.Enabled = _fields.Enabled = _reset.Enabled = !busy;
            UiTick();
        }

        private void SetActionStatus(string text, Color color)
        {
            if (IsDisposed || Disposing) return;
            _actionStatus.Text = text;
            _actionStatus.ForeColor = color;
        }

        private GameSession RequireSession()
        {
            GameSession session = _session();
            if (session == null || !session.IsUsable)
                throw new InvalidOperationException("Connect on the Connection tab first.");
            return session;
        }

        private async Task SafeSend()
        {
            GameSession session = RequireSession();
            MessageTemplate template = Snapshot();
            byte[] payload = template.EncodePayload();
            await Task.Run(delegate { session.SendFrame(template.Identifier, payload, template.Version); });
            if (IsDisposed || Disposing) return;
            string summary = "Sent " + template.Name + " (ID " + template.Identifier + ", " + payload.Length + " B payload)";
            SetActionStatus(summary, UiTheme.Success);
            _log("builder " + summary);
        }

        private async Task SafeSendRaw()
        {
            GameSession session = RequireSession();
            MessageTemplate template = Snapshot();
            byte[] frame = template.EncodeFrame();
            await Task.Run(delegate { session.SendRaw(frame); });
            if (IsDisposed || Disposing) return;
            string summary = "Sent raw frame: ID " + template.Identifier + ", " + frame.Length + " B (no session crypto)";
            SetActionStatus(summary, UiTheme.Success);
            _log("builder " + summary);
        }

        private async Task SafeSendAndWait()
        {
            GameSession session = RequireSession();
            MessageTemplate template = Snapshot();
            byte[] payload = template.EncodePayload();
            await Task.Run(delegate { session.SendFrame(template.Identifier, payload, template.Version); });
            if (IsDisposed || Disposing) return;
            _log("builder sent ID " + template.Identifier + "; waiting for any common reply...");
            Frame reply = await session.WaitAnyFrameAsync(CommonReplyIds, 3000);
            if (IsDisposed || Disposing) return;
            string summary = reply == null ? "No common reply within 3 s; inspect the shared log"
                : "Reply " + reply.Id + ": " + reply.Payload.Length + " B decrypted, version " + reply.Version;
            SetActionStatus(summary, reply == null ? UiTheme.Muted : UiTheme.Success);
            _log("builder " + summary);
        }

        private void CopyPreview()
        {
            if (_preview.TextLength == 0) return;
            try { Clipboard.SetText(_preview.Text); }
            catch (Exception ex) { SetActionStatus("Could not copy preview: " + ex.Message, UiTheme.Danger); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
