// WinForms designer layout for PrintAndApplyForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class PrintAndApplyForm
{
    private void InitializeComponent()
    {
        _caption = new Label();
        _input = new TextBox();
        _accept = new RoundedButton();
        this.SuspendLayout();
        this.ClientSize = new Size(360, 172);

        _caption.Text = "Номер рулона";
        _caption.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _caption.ForeColor = Color.FromArgb(32, 44, 60);
        _caption.BackColor = Color.Transparent;
        _caption.AutoSize = false;
        _caption.AutoEllipsis = true;
        _caption.TextAlign = ContentAlignment.MiddleLeft;
        _caption.Location = new Point(12, 8);
        _caption.Size = new Size(336, 32);
        _caption.Name = "caption";
        _input.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _input.MaxLength = 10;
        _input.Location = new Point(12, 43);
        _input.Size = new Size(336, 40);
        _input.Name = "input";
        _accept.Text = "ПЕЧАТЬ И НАНЕСЕНИЕ";
        _accept.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _accept.ForeColor = Color.White;
        _accept.BackColor = Color.FromArgb(32, 92, 164);
        _accept.FlatStyle = FlatStyle.Flat;
        _accept.Height = 56;
        _accept.Cursor = Cursors.Hand;
        _accept.UseVisualStyleBackColor = false;
        _accept.FlatAppearance.BorderSize = 0;
        _accept.DialogResult = DialogResult.OK;
        _accept.Enabled = false;
        _accept.Location = new Point(12, 98);
        _accept.Size = new Size(336, 56);
        _accept.Name = "accept";

        this.Controls.Add(_caption);
        this.Controls.Add(_input);
        this.Controls.Add(_accept);

        this.Text = "Печать и нанесение";
        this.StartPosition = FormStartPosition.CenterParent;
        this.FormBorderStyle = FormBorderStyle.FixedDialog;
        this.MaximizeBox = false;
        this.MinimizeBox = false;
        this.ShowInTaskbar = false;
        this.AcceptButton = _accept;
        this.Name = "PrintAndApplyForm";
        this.ResumeLayout(false);
    }

    private Label _caption;
    private TextBox _input;
    private RoundedButton _accept;
}
