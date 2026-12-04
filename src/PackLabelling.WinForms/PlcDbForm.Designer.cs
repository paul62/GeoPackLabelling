// WinForms designer layout for PlcDbForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class PlcDbForm
{
    private void InitializeComponent()
    {
        _plcs = new ComboBox();
        _status = new Label();
        _values = new DataGridView();
        _layout = new TableLayoutPanel();
        _valuesColumn0 = new DataGridViewTextBoxColumn();
        _valuesColumn1 = new DataGridViewTextBoxColumn();
        _valuesColumn2 = new DataGridViewTextBoxColumn();
        ((System.ComponentModel.ISupportInitialize)_values).BeginInit();
        _layout.SuspendLayout();
        this.SuspendLayout();
        this.ClientSize = new Size(800, 700);

        _plcs.DropDownStyle = ComboBoxStyle.DropDownList;
        _plcs.Dock = DockStyle.Fill;
        _plcs.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _plcs.DisplayMember = "Title";
        _plcs.Name = "plcs";
        _status.Text = "";
        _status.Font = new Font("Segoe UI", 15F, FontStyle.Regular, GraphicsUnit.Pixel);
        _status.ForeColor = Color.FromArgb(32, 44, 60);
        _status.BackColor = Color.Transparent;
        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Dock = DockStyle.Fill;
        _status.Name = "status";
        _values.Dock = DockStyle.Fill;
        _values.ReadOnly = true;
        _values.AllowUserToAddRows = false;
        _values.AllowUserToDeleteRows = false;
        _values.RowHeadersVisible = false;
        _values.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _values.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _values.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _values.Name = "values";
        _layout.Dock = DockStyle.Fill;
        _layout.Padding = new Padding(10);
        _layout.ColumnCount = 1;
        _layout.RowCount = 3;
        _layout.Name = "layout";
        _valuesColumn0.Name = "Блок";
        _valuesColumn0.HeaderText = "Блок";
        _valuesColumn1.Name = "Поле";
        _valuesColumn1.HeaderText = "Поле";
        _valuesColumn2.Name = "Значение";
        _valuesColumn2.HeaderText = "Значение";

        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _values.Columns.AddRange(new DataGridViewColumn[] { _valuesColumn0, _valuesColumn1, _valuesColumn2 });
        _layout.Controls.Add(_plcs, 0, 0);
        _layout.Controls.Add(_status, 0, 1);
        _layout.Controls.Add(_values, 0, 2);
        this.Controls.Add(_layout);

        this.Text = "Данные DB";
        this.BackColor = Color.FromArgb(241, 244, 248);
        this.StartPosition = FormStartPosition.CenterParent;
        this.MinimumSize = new Size(640, 400);
        this.Name = "PlcDbForm";
        ((System.ComponentModel.ISupportInitialize)_values).EndInit();
        _layout.ResumeLayout(false);
        this.ResumeLayout(false);
        _layout.PerformLayout();
    }

    private ComboBox _plcs;
    private Label _status;
    private DataGridView _values;
    private TableLayoutPanel _layout;
    private DataGridViewTextBoxColumn _valuesColumn0;
    private DataGridViewTextBoxColumn _valuesColumn1;
    private DataGridViewTextBoxColumn _valuesColumn2;
}
