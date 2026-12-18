using System.Drawing;
using System.Windows.Forms;

namespace Pisonet.Agent
{
    public static class Prompt
    {
        public static string Show(string label, string title)
        {
            Form f = new Form();
            f.Text = title;
            f.ClientSize = new Size(360, 120);
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MinimizeBox = false;
            f.MaximizeBox = false;
            f.TopMost = true;

            Label l = new Label();
            l.Text = label;
            l.Left = 12;
            l.Top = 12;
            l.Width = 330;
            f.Controls.Add(l);

            TextBox tb = new TextBox();
            tb.Left = 12;
            tb.Top = 36;
            tb.Width = 330;
            f.Controls.Add(tb);

            Button ok = new Button();
            ok.Text = "OK";
            ok.DialogResult = DialogResult.OK;
            ok.Left = 186;
            ok.Top = 74;
            ok.Width = 75;
            f.Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Left = 267;
            cancel.Top = 74;
            cancel.Width = 75;
            f.Controls.Add(cancel);

            f.AcceptButton = ok;
            f.CancelButton = cancel;

            DialogResult r = f.ShowDialog();
            return r == DialogResult.OK ? tb.Text : null;
        }
    }
}
