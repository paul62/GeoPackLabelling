// WinForms designer layout for PlcExchangeForm.

#nullable disable

namespace PackLabelling.WinForms;

partial class PlcExchangeForm
{
    private void InitializeComponent()
    {
        _device = new ComboBox();
        _pause = new CheckBox();
        _status = new Label();
        _log = new DataGridView();
        _packet = new TextBox();
        _copy = new RoundedButton();
        _tools = new TableLayoutPanel();
        _layout = new TableLayoutPanel();
        _logColumn0 = new DataGridViewTextBoxColumn();
        _logColumn1 = new DataGridViewTextBoxColumn();
        _logColumn2 = new DataGridViewTextBoxColumn();
        _logColumn3 = new DataGridViewTextBoxColumn();
        _logColumn4 = new DataGridViewTextBoxColumn();
        ((System.ComponentModel.ISupportInitialize)_log).BeginInit();
        _tools.SuspendLayout();
        _layout.SuspendLayout();
        this.SuspendLayout();
        this.ClientSize = new Size(1100, 720);

        _device.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _device.DropDownStyle = ComboBoxStyle.DropDownList;
        _device.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _device.AccessibleName = "ПЛК";
        _device.Name = "device";
        _pause.Text = "Пауза";
        _pause.AutoSize = true;
        _pause.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _pause.Anchor = AnchorStyles.Left;
        _pause.Name = "pause";
        _status.Text = "";
        _status.Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
        _status.ForeColor = Color.FromArgb(32, 44, 60);
        _status.BackColor = Color.Transparent;
        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Dock = DockStyle.Fill;
        _status.Name = "status";
        _log.Dock = DockStyle.Fill;
        _log.ReadOnly = true;
        _log.AllowUserToAddRows = false;
        _log.AllowUserToDeleteRows = false;
        _log.RowHeadersVisible = false;
        _log.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _log.MultiSelect = false;
        _log.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _log.Font = new Font("Segoe UI", 15F, FontStyle.Regular, GraphicsUnit.Pixel);
        _log.RowTemplate.Height = 30;
        _log.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText;
        _log.Name = "log";
        _packet.Dock = DockStyle.Fill;
        _packet.ReadOnly = true;
        _packet.Multiline = true;
        _packet.ScrollBars = ScrollBars.Vertical;
        _packet.Font = new Font("Consolas", 15, GraphicsUnit.Pixel);
        _packet.AccessibleName = "Данные записи обмена";
        _packet.Name = "packet";
        _copy.Text = "Копировать";
        _copy.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _copy.ForeColor = Color.White;
        _copy.BackColor = Color.FromArgb(32, 92, 164);
        _copy.FlatStyle = FlatStyle.Flat;
        _copy.Height = 38;
        _copy.Cursor = Cursors.Hand;
        _copy.UseVisualStyleBackColor = false;
        _copy.FlatAppearance.BorderSize = 0;
        _copy.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _copy.Enabled = false;
        _copy.Name = "copy";
        _tools.Dock = DockStyle.Fill;
        _tools.Margin = Padding.Empty;
        _tools.RowCount = 1;
        _tools.ColumnCount = 3;
        _tools.Name = "tools";
        _layout.Dock = DockStyle.Fill;
        _layout.ColumnCount = 1;
        _layout.RowCount = 4;
        _layout.Padding = new Padding(12);
        _layout.Name = "layout";
        _logColumn0.Name = "Время";
        _logColumn0.HeaderText = "Время";
        _logColumn0.FillWeight = 108F;
        _logColumn0.SortMode = DataGridViewColumnSortMode.NotSortable;
        _logColumn1.Name = "ПЛК";
        _logColumn1.HeaderText = "ПЛК";
        _logColumn1.FillWeight = 190F;
        _logColumn1.SortMode = DataGridViewColumnSortMode.NotSortable;
        _logColumn2.Name = "Tx / Rx";
        _logColumn2.HeaderText = "Tx / Rx";
        _logColumn2.FillWeight = 66F;
        _logColumn2.SortMode = DataGridViewColumnSortMode.NotSortable;
        _logColumn3.Name = "Операция";
        _logColumn3.HeaderText = "Операция";
        _logColumn3.FillWeight = 110F;
        _logColumn3.SortMode = DataGridViewColumnSortMode.NotSortable;
        _logColumn4.Name = "Данные";
        _logColumn4.HeaderText = "Данные";
        _logColumn4.FillWeight = 350F;
        _logColumn4.SortMode = DataGridViewColumnSortMode.NotSortable;

        _tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106F));
        _tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144F));
        _tools.RowStyles.Add(new RowStyle(SizeType.Percent,100F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 152F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
        _log.Columns.AddRange(new DataGridViewColumn[] { _logColumn0, _logColumn1, _logColumn2, _logColumn3, _logColumn4 });
        _tools.Controls.Add(_device, 0, 0);
        _tools.Controls.Add(_pause, 1, 0);
        _tools.Controls.Add(_copy, 2, 0);
        _layout.Controls.Add(_tools, 0, 0);
        _layout.Controls.Add(_log, 0, 1);
        _layout.Controls.Add(_packet, 0, 2);
        _layout.Controls.Add(_status, 0, 3);
        this.Controls.Add(_layout);

        this.Text = "Обмен с ПЛК";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        this.StartPosition = FormStartPosition.CenterParent;
        this.MinimumSize = new Size(760, 500);
        this.Name = "PlcExchangeForm";
        ((System.ComponentModel.ISupportInitialize)_log).EndInit();
        _tools.ResumeLayout(false);
        _layout.ResumeLayout(false);
        this.ResumeLayout(false);
        _tools.PerformLayout();
        _layout.PerformLayout();
    }

    private ComboBox _device;
    private CheckBox _pause;
    private Label _status;
    private DataGridView _log;
    private TextBox _packet;
    private RoundedButton _copy;
    private TableLayoutPanel _tools;
    private TableLayoutPanel _layout;
    private DataGridViewTextBoxColumn _logColumn0;
    private DataGridViewTextBoxColumn _logColumn1;
    private DataGridViewTextBoxColumn _logColumn2;
    private DataGridViewTextBoxColumn _logColumn3;
    private DataGridViewTextBoxColumn _logColumn4;
}
