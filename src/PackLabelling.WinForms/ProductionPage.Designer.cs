// WinForms designer layout for ProductionPage.

#nullable disable

namespace PackLabelling.WinForms;

partial class ProductionPage
{
    private void InitializeComponent()
    {
        _historyGrid = new DataGridView();
        _batchView = new RoundedButton();
        _batches = new BatchesPanel();
        _historyHeading = new Label();
        _historyOpen = new RoundedButton();
        _historyGridColumn0 = new DataGridViewTextBoxColumn();
        _historyGridColumn1 = new DataGridViewTextBoxColumn();
        _historyGridColumn2 = new DataGridViewTextBoxColumn();
        _historyGridColumn3 = new DataGridViewCheckBoxColumn();
        _historyGridColumn4 = new DataGridViewCheckBoxColumn();
        ((System.ComponentModel.ISupportInitialize)_historyGrid).BeginInit();
        this.SuspendLayout();
        this.Size = new Size(1902, 888);

        _historyGrid.ReadOnly = true;
        _historyGrid.AllowUserToAddRows = false;
        _historyGrid.RowHeadersVisible = false;
        _historyGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _historyGrid.BackgroundColor = Color.FromArgb(246, 248, 251);
        _historyGrid.Name = "PrintHistory";
        _historyGrid.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _historyGrid.RowTemplate.Height = 44;
        _historyGrid.ColumnHeadersHeight = 48;
        _historyGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _historyGrid.VirtualMode = true;
        _historyGrid.AllowUserToDeleteRows = false;
        _historyGrid.MultiSelect = false;
        _historyGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _historyGrid.Location = new Point(12, 76);
        _historyGrid.Size = new Size(1878, 800);
        _batchView.Text = "ПАРТИИ";
        _batchView.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _batchView.ForeColor = Color.White;
        _batchView.BackColor = Color.FromArgb(32, 92, 164);
        _batchView.FlatStyle = FlatStyle.Flat;
        _batchView.Height = 56;
        _batchView.Cursor = Cursors.Hand;
        _batchView.UseVisualStyleBackColor = false;
        _batchView.FlatAppearance.BorderSize = 0;
        _batchView.Location = new Point(1410, 8);
        _batchView.Size = new Size(212, 56);
        _batchView.Name = "batchView";
        _batches.Visible = false;
        _batches.Location = new Point(12, 76);
        _batches.Size = new Size(1878, 800);
        _batches.Name = "batches";
        _historyHeading.Text = "ПРОДУКЦИЯ";
        _historyHeading.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _historyHeading.ForeColor = Color.FromArgb(32, 44, 60);
        _historyHeading.BackColor = Color.Transparent;
        _historyHeading.AutoSize = false;
        _historyHeading.AutoEllipsis = true;
        _historyHeading.TextAlign = ContentAlignment.MiddleLeft;
        _historyHeading.Location = new Point(12, 8);
        _historyHeading.Size = new Size(1366, 48);
        _historyHeading.Name = "historyHeading";
        _historyOpen.Text = "ПРОСМОТР";
        _historyOpen.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _historyOpen.ForeColor = Color.White;
        _historyOpen.BackColor = Color.FromArgb(32, 92, 164);
        _historyOpen.FlatStyle = FlatStyle.Flat;
        _historyOpen.Height = 56;
        _historyOpen.Cursor = Cursors.Hand;
        _historyOpen.UseVisualStyleBackColor = false;
        _historyOpen.FlatAppearance.BorderSize = 0;
        _historyOpen.Location = new Point(1634, 8);
        _historyOpen.Size = new Size(256, 56);
        _historyOpen.Name = "historyOpen";
        _historyGridColumn0.Name = "Время";
        _historyGridColumn0.HeaderText = "Время";
        _historyGridColumn1.Name = "Маркиратор";
        _historyGridColumn1.HeaderText = "Маркиратор";
        _historyGridColumn2.Name = "Изделие";
        _historyGridColumn2.HeaderText = "Изделие";
        _historyGridColumn3.Name = "Applied";
        _historyGridColumn3.HeaderText = "Нанесено";
        _historyGridColumn4.Name = "Synchronized";
        _historyGridColumn4.HeaderText = "Синхронизация";
        _historyGridColumn4.ThreeState = true;

        _historyGrid.Columns.AddRange(new DataGridViewColumn[] { _historyGridColumn0, _historyGridColumn1, _historyGridColumn2, _historyGridColumn3, _historyGridColumn4 });
        this.Controls.Add(_historyHeading);
        this.Controls.Add(_historyGrid);
        this.Controls.Add(_historyOpen);
        this.Controls.Add(_batchView);
        this.Controls.Add(_batches);

        this.Name = "HistoryPage";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        ((System.ComponentModel.ISupportInitialize)_historyGrid).EndInit();
        this.ResumeLayout(false);
    }

    private DataGridView _historyGrid;
    private RoundedButton _batchView;
    private BatchesPanel _batches;
    private Label _historyHeading;
    private RoundedButton _historyOpen;
    private DataGridViewTextBoxColumn _historyGridColumn0;
    private DataGridViewTextBoxColumn _historyGridColumn1;
    private DataGridViewTextBoxColumn _historyGridColumn2;
    private DataGridViewCheckBoxColumn _historyGridColumn3;
    private DataGridViewCheckBoxColumn _historyGridColumn4;
}
