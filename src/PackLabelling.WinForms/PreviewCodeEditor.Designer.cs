// WinForms designer layout for PreviewCodeEditor.

#nullable disable

namespace PackLabelling.WinForms;

partial class PreviewCodeEditor
{
    private void InitializeComponent()
    {
        _rows = new Panel();
        _status = new Label();
        _apply = new RoundedButton();
        _cancel = new RoundedButton();
        _clear = new RoundedButton();
        _generate = new RoundedButton();
        _qr = new CheckBox();
        _ean = new CheckBox();
        _code128 = new CheckBox();
        this.SuspendLayout();
        this.ClientSize = new Size(900, 650);

        _rows.AutoScroll = true;
        _rows.Location = new Point(12, 106);
        _rows.Size = new Size(876, 426);
        _rows.Name = "rows";
        _status.Text = "";
        _status.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _status.ForeColor = Color.FromArgb(180, 45, 45);
        _status.BackColor = Color.Transparent;
        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Location = new Point(12, 540);
        _status.Size = new Size(876, 32);
        _status.Name = "status";
        _apply.Text = "Применить";
        _apply.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _apply.ForeColor = Color.White;
        _apply.BackColor = Color.FromArgb(32, 92, 164);
        _apply.FlatStyle = FlatStyle.Flat;
        _apply.Height = 56;
        _apply.Cursor = Cursors.Hand;
        _apply.UseVisualStyleBackColor = false;
        _apply.FlatAppearance.BorderSize = 0;
        _apply.Location = new Point(306, 581);
        _apply.Size = new Size(286, 54);
        _apply.Name = "apply";
        _cancel.Text = "Закрыть";
        _cancel.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _cancel.ForeColor = Color.White;
        _cancel.BackColor = Color.FromArgb(32, 92, 164);
        _cancel.FlatStyle = FlatStyle.Flat;
        _cancel.Height = 56;
        _cancel.Cursor = Cursors.Hand;
        _cancel.UseVisualStyleBackColor = false;
        _cancel.FlatAppearance.BorderSize = 0;
        _cancel.Location = new Point(600, 581);
        _cancel.Size = new Size(286, 54);
        _cancel.Name = "cancel";
        _clear.Text = "Очистить";
        _clear.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _clear.ForeColor = Color.White;
        _clear.BackColor = Color.FromArgb(32, 92, 164);
        _clear.FlatStyle = FlatStyle.Flat;
        _clear.Height = 56;
        _clear.Cursor = Cursors.Hand;
        _clear.UseVisualStyleBackColor = false;
        _clear.FlatAppearance.BorderSize = 0;
        _clear.Location = new Point(12, 581);
        _clear.Size = new Size(286, 54);
        _clear.Name = "clear";
        _generate.Text = "Сгенерировать";
        _generate.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _generate.ForeColor = Color.White;
        _generate.BackColor = Color.FromArgb(32, 92, 164);
        _generate.FlatStyle = FlatStyle.Flat;
        _generate.Height = 56;
        _generate.Cursor = Cursors.Hand;
        _generate.UseVisualStyleBackColor = false;
        _generate.FlatAppearance.BorderSize = 0;
        _generate.Location = new Point(12, 52);
        _generate.Size = new Size(876, 46);
        _generate.Name = "generate";
        _qr.Text = "QR";
        _qr.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _qr.Location = new Point(12, 8);
        _qr.Size = new Size(292, 36);
        _qr.Name = "qr";
        _ean.Text = "EAN-13";
        _ean.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _ean.Location = new Point(304, 8);
        _ean.Size = new Size(292, 36);
        _ean.Name = "ean";
        _code128.Text = "Логистический Code 128";
        _code128.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _code128.Location = new Point(596, 8);
        _code128.Size = new Size(292, 36);
        _code128.Name = "code128";

        this.Controls.Add(_qr);
        this.Controls.Add(_ean);
        this.Controls.Add(_code128);
        this.Controls.Add(_rows);
        this.Controls.Add(_status);
        this.Controls.Add(_clear);
        this.Controls.Add(_apply);
        this.Controls.Add(_cancel);
        this.Controls.Add(_generate);

        this.Text = "Штрихкоды и QR для просмотра";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        this.StartPosition = FormStartPosition.CenterParent;
        this.MinimumSize = new Size(760, 520);
        this.MinimizeBox = false;
        this.CancelButton = _cancel;
        this.Name = "PreviewCodeEditor";
        this.ResumeLayout(false);
    }

    private Panel _rows;
    private Label _status;
    private RoundedButton _apply;
    private RoundedButton _cancel;
    private RoundedButton _clear;
    private RoundedButton _generate;
    private CheckBox _qr;
    private CheckBox _ean;
    private CheckBox _code128;
}
