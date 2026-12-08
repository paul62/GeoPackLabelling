// WinForms designer layout for ArticleEditor.

#nullable disable

namespace PackLabelling.WinForms;

partial class ArticleEditor
{
    private void InitializeComponent()
    {
        _fields = new DataGridView();
        _title = new Label();
        _message = new Label();
        _save = new RoundedButton();
        _cancel = new RoundedButton();
        _preview = new RoundedButton();
        _fieldsColumn0 = new DataGridViewTextBoxColumn();
        _fieldsColumn1 = new DataGridViewTextBoxColumn();
        _fieldsColumn2 = new DataGridViewTextBoxColumn();
        _fieldsColumn3 = new DataGridViewTextBoxColumn();
        ((System.ComponentModel.ISupportInitialize)_fields).BeginInit();
        this.SuspendLayout();
        this.Size = new Size(1100, 650);

        _fields.AllowUserToAddRows = false;
        _fields.AllowUserToDeleteRows = false;
        _fields.RowHeadersVisible = false;
        _fields.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _fields.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _fields.RowTemplate.Height = 32;
        _fields.ColumnHeadersVisible = false;
        _fields.BackgroundColor = Color.FromArgb(246, 248, 251);
        _fields.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _fields.Location = new Point(12, 64);
        _fields.Size = new Size(1076, 410);
        _fields.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _fields.Name = "fields";
        _title.Text = "НОВЫЙ АРТИКУЛ";
        _title.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _title.ForeColor = Color.FromArgb(32, 44, 60);
        _title.BackColor = Color.Transparent;
        _title.AutoSize = false;
        _title.AutoEllipsis = true;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Location = new Point(16, 8);
        _title.Size = new Size(1068, 44);
        _title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _title.Name = "title";
        _message.Text = "";
        _message.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _message.ForeColor = Color.FromArgb(32, 44, 60);
        _message.BackColor = Color.Transparent;
        _message.AutoSize = false;
        _message.AutoEllipsis = true;
        _message.TextAlign = ContentAlignment.MiddleLeft;
        _message.Location = new Point(16, 486);
        _message.Size = new Size(1068, 72);
        _message.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _message.Name = "message";
        _save.Text = "СОХРАНИТЬ";
        _save.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _save.ForeColor = Color.White;
        _save.BackColor = Color.FromArgb(32, 92, 164);
        _save.FlatStyle = FlatStyle.Flat;
        _save.Height = 56;
        _save.Cursor = Cursors.Hand;
        _save.UseVisualStyleBackColor = false;
        _save.FlatAppearance.BorderSize = 0;
        _save.Location = new Point(564, 574);
        _save.Size = new Size(256, 56);
        _save.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _save.Name = "save";
        _cancel.Text = "ОТМЕНА";
        _cancel.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _cancel.ForeColor = Color.White;
        _cancel.BackColor = Color.FromArgb(32, 92, 164);
        _cancel.FlatStyle = FlatStyle.Flat;
        _cancel.Height = 56;
        _cancel.Cursor = Cursors.Hand;
        _cancel.UseVisualStyleBackColor = false;
        _cancel.FlatAppearance.BorderSize = 0;
        _cancel.Location = new Point(832, 574);
        _cancel.Size = new Size(256, 56);
        _cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _cancel.Name = "cancel";
        _preview.Text = "ПРЕДПРОСМОТР";
        _preview.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _preview.ForeColor = Color.White;
        _preview.BackColor = Color.FromArgb(32, 92, 164);
        _preview.FlatStyle = FlatStyle.Flat;
        _preview.FlatAppearance.BorderSize = 0;
        _preview.Location = new Point(296, 574);
        _preview.Size = new Size(256, 56);
        _preview.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _preview.Visible = false;
        _preview.Name = "preview";
        _fieldsColumn0.Name = "field";
        _fieldsColumn0.HeaderText = "ПОЛЕ";
        _fieldsColumn0.FillWeight = 45F;
        _fieldsColumn0.ReadOnly = true;
        _fieldsColumn1.Name = "value";
        _fieldsColumn1.HeaderText = "ЗНАЧЕНИЕ";
        _fieldsColumn1.FillWeight = 55F;
        _fieldsColumn1.MaxInputLength = 250;

        _fieldsColumn2.Name = "pairedField";
        _fieldsColumn2.FillWeight = 45F;
        _fieldsColumn2.ReadOnly = true;
        _fieldsColumn3.Name = "pairedValue";
        _fieldsColumn3.FillWeight = 55F;
        _fieldsColumn3.MaxInputLength = 250;
        _fields.Columns.AddRange(new DataGridViewColumn[] { _fieldsColumn0, _fieldsColumn1, _fieldsColumn2, _fieldsColumn3 });
        this.Controls.Add(_title);
        this.Controls.Add(_fields);
        this.Controls.Add(_message);
        this.Controls.Add(_save);
        this.Controls.Add(_cancel);
        this.Controls.Add(_preview);

        this.Name = "ManualArticleEditor";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        ((System.ComponentModel.ISupportInitialize)_fields).EndInit();
        this.ResumeLayout(false);
    }

    private DataGridView _fields;
    private Label _title;
    private Label _message;
    private RoundedButton _save;
    private RoundedButton _cancel;
    private RoundedButton _preview;
    private DataGridViewTextBoxColumn _fieldsColumn0;
    private DataGridViewTextBoxColumn _fieldsColumn1;
    private DataGridViewTextBoxColumn _fieldsColumn2;
    private DataGridViewTextBoxColumn _fieldsColumn3;
}
