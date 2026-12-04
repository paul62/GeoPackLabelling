// WinForms designer layout for LocalBatchForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class LocalBatchForm
{
    private void InitializeComponent()
    {
        _article = new Label();
        _numberLabel = new Label();
        _dateLabel = new Label();
        _batch = new TextBox();
        _batchDate = new DateTimePicker();
        _accept = new RoundedButton();
        _cancel = new RoundedButton();
        this.SuspendLayout();
        this.ClientSize = new Size(440, 200);

        _article.Text = "EKN —";
        _article.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _article.ForeColor = Color.FromArgb(32, 44, 60);
        _article.BackColor = Color.Transparent;
        _article.AutoSize = false;
        _article.AutoEllipsis = true;
        _article.TextAlign = ContentAlignment.MiddleLeft;
        _article.Location = new Point(12, 8);
        _article.Size = new Size(416, 32);
        _article.Name = "article";
        _numberLabel.Text = "Партия";
        _numberLabel.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _numberLabel.ForeColor = Color.FromArgb(32, 44, 60);
        _numberLabel.BackColor = Color.Transparent;
        _numberLabel.AutoSize = false;
        _numberLabel.AutoEllipsis = true;
        _numberLabel.TextAlign = ContentAlignment.MiddleLeft;
        _numberLabel.Location = new Point(12, 49);
        _numberLabel.Size = new Size(170, 32);
        _numberLabel.Name = "numberLabel";
        _dateLabel.Text = "Дата партии";
        _dateLabel.Font = new Font("Segoe UI", 17F, FontStyle.Regular, GraphicsUnit.Pixel);
        _dateLabel.ForeColor = Color.FromArgb(32, 44, 60);
        _dateLabel.BackColor = Color.Transparent;
        _dateLabel.AutoSize = false;
        _dateLabel.AutoEllipsis = true;
        _dateLabel.TextAlign = ContentAlignment.MiddleLeft;
        _dateLabel.Location = new Point(12, 91);
        _dateLabel.Size = new Size(170, 32);
        _dateLabel.Name = "dateLabel";
        _batch.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _batch.MaxLength = 10;
        _batch.Location = new Point(186, 49);
        _batch.Size = new Size(242, 32);
        _batch.Name = "batch";
        _batchDate.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _batchDate.Format = DateTimePickerFormat.Custom;
        _batchDate.CustomFormat = "dd.MM.yyyy";
        _batchDate.Location = new Point(186, 91);
        _batchDate.Size = new Size(242, 32);
        _batchDate.Name = "batchDate";
        _accept.Text = "Выбрать";
        _accept.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _accept.ForeColor = Color.White;
        _accept.BackColor = Color.FromArgb(32, 92, 164);
        _accept.FlatStyle = FlatStyle.Flat;
        _accept.Height = 56;
        _accept.Cursor = Cursors.Hand;
        _accept.UseVisualStyleBackColor = false;
        _accept.FlatAppearance.BorderSize = 0;
        _accept.DialogResult = DialogResult.OK;
        _accept.Location = new Point(12, 144);
        _accept.Size = new Size(200, 44);
        _accept.Name = "accept";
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
        _cancel.Location = new Point(228, 144);
        _cancel.Size = new Size(200, 44);
        _cancel.Name = "cancel";

        this.Controls.Add(_article);
        this.Controls.Add(_numberLabel);
        this.Controls.Add(_dateLabel);
        this.Controls.Add(_batch);
        this.Controls.Add(_batchDate);
        this.Controls.Add(_accept);
        this.Controls.Add(_cancel);

        this.Text = "Локальная партия";
        this.StartPosition = FormStartPosition.CenterParent;
        this.FormBorderStyle = FormBorderStyle.FixedDialog;
        this.MaximizeBox = false;
        this.MinimizeBox = false;
        this.ShowInTaskbar = false;
        this.AcceptButton = _accept;
        this.CancelButton = _cancel;
        this.Name = "LocalBatchForm";
        this.ResumeLayout(false);
    }

    private Label _article;
    private Label _numberLabel;
    private Label _dateLabel;
    private TextBox _batch;
    private DateTimePicker _batchDate;
    private RoundedButton _accept;
    private RoundedButton _cancel;
}
