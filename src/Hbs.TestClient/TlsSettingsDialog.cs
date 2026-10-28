using System;
using System.Drawing;
using System.Windows.Forms;

namespace Hbs.TestClient
{
    internal sealed class TlsUiSettings
    {
        internal string ServerName = string.Empty;
        internal string CertificateSha256 = string.Empty;
        internal string Summary { get { return (CertificateSha256.Length == 0 ? "System trust" : "Pinned certificate") + " · name " + (ServerName.Length == 0 ? "= host" : ServerName); } }
    }

    internal sealed class TlsSettingsDialog : Form
    {
        private readonly TextBox _name = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox _pin = new TextBox { Dock = DockStyle.Fill };
        private readonly Label _error = new Label { Dock = DockStyle.Fill, AutoSize = true, ForeColor = UiTheme.Danger, Tag = "danger" };
        private readonly TlsUiSettings _settings;

        private TlsSettingsDialog(TlsUiSettings settings)
        {
            _settings = settings;
            Text = "Game TLS settings";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(590, 290);
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = "Certificate server name (optional; defaults to Host)", AutoSize = true }, 0, 0);
            _name.Text = settings.ServerName;
            layout.Controls.Add(_name, 0, 1);
            layout.Controls.Add(new Label { Text = "Certificate SHA-256 fingerprint (optional; 64 hexadecimal digits)", AutoSize = true, Margin = new Padding(3, 10, 3, 3) }, 0, 2);
            _pin.Text = settings.CertificateSha256;
            layout.Controls.Add(_pin, 0, 3);
            layout.Controls.Add(new Label { Text = "Leave the fingerprint empty to use system certificate trust. A pin trusts only that certificate, including a self-signed certificate. The server name must always match the certificate.", AutoSize = true, MaximumSize = new Size(550, 0), Tag = "muted", Margin = new Padding(3, 10, 3, 3) }, 0, 4);
            layout.Controls.Add(_error, 0, 5);
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            Button save = new Button { Text = "Save settings", AutoSize = true, Tag = "primary", MinimumSize = new Size(120, 32) };
            Button cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 32) };
            save.Click += Save;
            actions.Controls.Add(save); actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, 6);
            Controls.Add(layout);
            AcceptButton = save;
            CancelButton = cancel;
            UiTheme.Apply(this);
        }

        private void Save(object sender, EventArgs e)
        {
            string pin = _pin.Text.Replace(" ", string.Empty).Replace(":", string.Empty).Replace("-", string.Empty).Trim();
            if (pin.Length != 0 && (pin.Length != 64 || !IsHex(pin)))
            {
                _error.Text = "Enter a complete 64-digit SHA-256 fingerprint, or leave it empty.";
                _pin.Focus();
                return;
            }
            _settings.ServerName = _name.Text.Trim();
            _settings.CertificateSha256 = pin.ToUpperInvariant();
            DialogResult = DialogResult.OK;
        }

        private static bool IsHex(string value)
        {
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }

        internal static bool Edit(IWin32Window owner, TlsUiSettings settings)
        {
            using (TlsSettingsDialog dialog = new TlsSettingsDialog(settings)) return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
