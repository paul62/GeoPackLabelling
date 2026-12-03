// WinForms designer layout for MarkerControl.

#nullable disable

namespace PackLabelling.WinForms;

partial class MarkerControl
{
    private void InitializeComponent()
    {
        _title = new Label();
        _printer = new Label();
        _applicator = new Label();
        _print = new RoundedButton();
        _apply = new RoundedButton();
        _reset = new RoundedButton();
        this.SuspendLayout();
        this.Size = new Size(620, 164);

        _title.Text = "МАРКИРАТОР РУЛОНА";
        _title.Font = new Font("Segoe UI", 20F, FontStyle.Regular, GraphicsUnit.Pixel);
        _title.ForeColor = Color.FromArgb(32, 44, 60);
        _title.BackColor = Color.Transparent;
        _title.AutoSize = false;
        _title.AutoEllipsis = true;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Location = new Point(12, 8);
        _title.Size = new Size(596, 24);
        _title.Name = "title";
        _printer.Text = "";
        _printer.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _printer.ForeColor = Color.FromArgb(32, 44, 60);
        _printer.BackColor = Color.Transparent;
        _printer.AutoSize = false;
        _printer.AutoEllipsis = true;
        _printer.TextAlign = ContentAlignment.MiddleLeft;
        _printer.Location = new Point(12, 36);
        _printer.Size = new Size(596, 24);
        _printer.Name = "printer";
        _applicator.Text = "";
        _applicator.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _applicator.ForeColor = Color.FromArgb(32, 44, 60);
        _applicator.BackColor = Color.Transparent;
        _applicator.AutoSize = false;
        _applicator.AutoEllipsis = true;
        _applicator.TextAlign = ContentAlignment.MiddleLeft;
        _applicator.Location = new Point(12, 64);
        _applicator.Size = new Size(596, 24);
        _applicator.Name = "applicator";
        _print.Text = "ПЕЧАТЬ";
        _print.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _print.ForeColor = Color.White;
        _print.BackColor = Color.FromArgb(32, 92, 164);
        _print.FlatStyle = FlatStyle.Flat;
        _print.Height = 56;
        _print.Cursor = Cursors.Hand;
        _print.UseVisualStyleBackColor = false;
        _print.FlatAppearance.BorderSize = 0;
        _print.Location = new Point(8, 100);
        _print.Size = new Size(196, 56);
        _print.Name = "print";
        _apply.Text = "ПЕЧАТЬ И\nНАНЕСЕНИЕ";
        _apply.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _apply.ForeColor = Color.White;
        _apply.BackColor = Color.FromArgb(32, 92, 164);
        _apply.FlatStyle = FlatStyle.Flat;
        _apply.Height = 56;
        _apply.Cursor = Cursors.Hand;
        _apply.UseVisualStyleBackColor = false;
        _apply.FlatAppearance.BorderSize = 0;
        _apply.Location = new Point(212, 100);
        _apply.Size = new Size(196, 56);
        _apply.Name = "apply";
        _reset.Text = "СБРОС";
        _reset.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _reset.ForeColor = Color.White;
        _reset.BackColor = Color.FromArgb(32, 92, 164);
        _reset.FlatStyle = FlatStyle.Flat;
        _reset.Height = 56;
        _reset.Cursor = Cursors.Hand;
        _reset.UseVisualStyleBackColor = false;
        _reset.FlatAppearance.BorderSize = 0;
        _reset.Location = new Point(416, 100);
        _reset.Size = new Size(196, 56);
        _reset.Name = "reset";

        this.Controls.Add(_title);
        this.Controls.Add(_printer);
        this.Controls.Add(_applicator);
        this.Controls.Add(_print);
        this.Controls.Add(_apply);
        this.Controls.Add(_reset);

        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(255, 255, 255);
        this.Name = "MarkerControl";
        this.ResumeLayout(false);
    }

    private Label _title;
    private Label _printer;
    private Label _applicator;
    private RoundedButton _print;
    private RoundedButton _apply;
    private RoundedButton _reset;
}
