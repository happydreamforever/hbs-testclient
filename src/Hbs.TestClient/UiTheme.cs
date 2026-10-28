using System.Drawing;
using System.Windows.Forms;

namespace Hbs.TestClient
{
    internal static class UiTheme
    {
        internal static readonly Color Background = Color.FromArgb(243, 246, 251);
        internal static readonly Color Surface = Color.White;
        internal static readonly Color Ink = Color.FromArgb(23, 38, 60);
        internal static readonly Color Muted = Color.FromArgb(100, 116, 139);
        internal static readonly Color Accent = Color.FromArgb(37, 99, 235);
        internal static readonly Color Success = Color.FromArgb(15, 118, 110);
        internal static readonly Color Danger = Color.FromArgb(180, 35, 24);
        internal static readonly Color Border = Color.FromArgb(220, 228, 239);
        internal static readonly Color ConsoleBackground = Color.FromArgb(17, 28, 46);
        internal static readonly Font CodeFont = new Font("Consolas", 9f);
        private static readonly Font HeadingFont = new Font("Segoe UI", 10f, FontStyle.Bold);

        internal static void Apply(Control root)
        {
            string role = root.Tag as string;
            root.ForeColor = role == "muted" ? Muted : role == "danger" ? Danger : Ink;
            if (root is Form || role == "canvas") root.BackColor = Background;
            else if (root is Panel || root is TabPage || root is GroupBox) root.BackColor = Surface;
            Button button = root as Button;
            if (button != null)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = role == "danger" ? Danger : Border;
                button.UseVisualStyleBackColor = false;
                button.BackColor = role == "primary" ? Accent : Surface;
                button.ForeColor = role == "primary" ? Color.White : role == "danger" ? Danger : Ink;
                button.FlatAppearance.MouseOverBackColor = role == "primary" ? Color.FromArgb(29, 78, 216) : Background;
                button.Padding = new Padding(8, 2, 8, 2);
                button.Cursor = Cursors.Hand;
            }
            TextBox box = root as TextBox;
            if (box != null)
            {
                box.BorderStyle = role == "help" || role == "document" ? BorderStyle.None : BorderStyle.FixedSingle;
                bool code = role == "code" || (box.Multiline && box.ReadOnly && role != "help" && role != "document");
                box.BackColor = code ? ConsoleBackground : role == "help" ? Background : Surface;
                box.ForeColor = code ? Color.FromArgb(204, 222, 245) : role == "help" ? Muted : Ink;
                if (code) box.Font = CodeFont;
            }
            if (root is ComboBox || root is NumericUpDown) root.BackColor = Surface;
            if (role == "heading") root.Font = HeadingFont;
            foreach (Control child in root.Controls) Apply(child);
        }
    }
}
