// WinForms designer layout for AddBatchForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class AddBatchForm
{
    private void InitializeComponent()
    {
        _articleLabel = new Label();
        _numberLabel = new Label();
        _dateLabel = new Label();
        _article = new ComboBox();
        _number = new NumericUpDown();
        _date = new DateTimePicker();
        _status = new Label();
        _save = new RoundedButton();
        _cancel = new RoundedButton();
        ((System.ComponentModel.ISupportInitialize)_number).BeginInit();
        this.SuspendLayout();
        this.ClientSize = new Size(590, 228);

        _articleLabel.Text = "Артикул (EKN)";
        _articleLabel.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _articleLabel.ForeColor = Color.FromArgb(32, 44, 60);
        _articleLabel.BackColor = Color.Transparent;
        _articleLabel.AutoSize = false;
        _articleLabel.AutoEllipsis = true;
        _articleLabel.TextAlign = ContentAlignment.MiddleLeft;
        _articleLabel.Location = new Point(12, 12);
        _articleLabel.Size = new Size(146, 30);
        _articleLabel.Name = "articleLabel";
        _numberLabel.Text = "Номер партии";
        _numberLabel.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _numberLabel.ForeColor = Color.FromArgb(32, 44, 60);
        _numberLabel.BackColor = Color.Transparent;
        _numberLabel.AutoSize = false;
        _numberLabel.AutoEllipsis = true;
        _numberLabel.TextAlign = ContentAlignment.MiddleLeft;
        _numberLabel.Location = new Point(12, 50);
        _numberLabel.Size = new Size(146, 30);
        _numberLabel.Name = "numberLabel";
        _dateLabel.Text = "Дата партии";
        _dateLabel.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _dateLabel.ForeColor = Color.FromArgb(32, 44, 60);
        _dateLabel.BackColor = Color.Transparent;
        _dateLabel.AutoSize = false;
        _dateLabel.AutoEllipsis = true;
        _dateLabel.TextAlign = ContentAlignment.MiddleLeft;
        _dateLabel.Location = new Point(12, 88);
        _dateLabel.Size = new Size(146, 30);
        _dateLabel.Name = "dateLabel";
        _article.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _article.DropDownStyle = ComboBoxStyle.DropDownList;
        _article.Enabled = false;
        _article.Location = new Point(160, 12);
        _article.Size = new Size(418, 30);
        _article.Name = "article";
        _number.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _number.Minimum = 1M;
        _number.Maximum = 2147483647M;
        _number.Value = 1M;
        _number.Location = new Point(160, 50);
        _number.Size = new Size(418, 30);
        _number.Name = "number";
        _date.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _date.Format = DateTimePickerFormat.Custom;
        _date.CustomFormat = "dd.MM.yyyy";
        _date.Location = new Point(160, 88);
        _date.Size = new Size(418, 30);
        _date.Name = "date";
        _status.Text = "Загрузка артикулов…";
        _status.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _status.ForeColor = Color.FromArgb(32, 44, 60);
        _status.BackColor = Color.Transparent;
        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Location = new Point(12, 123);
        _status.Size = new Size(566, 43);
        _status.Name = "status";
        _save.Text = "Добавить";
        _save.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _save.ForeColor = Color.White;
        _save.BackColor = Color.FromArgb(32, 92, 164);
        _save.FlatStyle = FlatStyle.Flat;
        _save.Height = 56;
        _save.Cursor = Cursors.Hand;
        _save.UseVisualStyleBackColor = false;
        _save.FlatAppearance.BorderSize = 0;
        _save.Enabled = false;
        _save.Location = new Point(12, 172);
        _save.Size = new Size(278, 44);
        _save.Name = "save";
        _cancel.Text = "Отмена";
        _cancel.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _cancel.ForeColor = Color.White;
        _cancel.BackColor = Color.FromArgb(32, 92, 164);
        _cancel.FlatStyle = FlatStyle.Flat;
        _cancel.Height = 56;
        _cancel.Cursor = Cursors.Hand;
        _cancel.UseVisualStyleBackColor = false;
        _cancel.FlatAppearance.BorderSize = 0;
        _cancel.DialogResult = DialogResult.Cancel;
        _cancel.Location = new Point(300, 172);
        _cancel.Size = new Size(278, 44);
        _cancel.Name = "cancel";

        this.Controls.Add(_articleLabel);
        this.Controls.Add(_article);
        this.Controls.Add(_numberLabel);
        this.Controls.Add(_number);
        this.Controls.Add(_dateLabel);
        this.Controls.Add(_date);
        this.Controls.Add(_status);
        this.Controls.Add(_save);
        this.Controls.Add(_cancel);

        this.Text = "Добавить партию";
        this.BackColor = Color.FromArgb(241, 244, 248);
        this.StartPosition = FormStartPosition.CenterParent;
        this.FormBorderStyle = FormBorderStyle.FixedDialog;
        this.MaximizeBox = false;
        this.MinimizeBox = false;
        this.ShowInTaskbar = false;
        this.AcceptButton = _save;
        this.CancelButton = _cancel;
        this.Name = "AddBatchForm";
        ((System.ComponentModel.ISupportInitialize)_number).EndInit();
        this.ResumeLayout(false);
    }

    private Label _articleLabel;
    private Label _numberLabel;
    private Label _dateLabel;
    private ComboBox _article;
    private NumericUpDown _number;
    private DateTimePicker _date;
    private Label _status;
    private RoundedButton _save;
    private RoundedButton _cancel;
}
