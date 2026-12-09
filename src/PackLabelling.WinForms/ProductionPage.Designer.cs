// WinForms designer layout for ProductionPage.

#nullable disable

namespace PackLabelling.WinForms;

partial class ProductionPage
{
    private void InitializeComponent()
    {
        _historyGrid = new DataGridView();
        _previousProducts = new RoundedButton();
        _nextProducts = new RoundedButton();
        _batches = new BatchesPanel();
        _historyHeading = new Label();
        _rollCount = new Label();
        _historyOpen = new RoundedButton();
        _historyGridColumn0 = new DataGridViewTextBoxColumn();
        _historyGridColumn1 = new DataGridViewTextBoxColumn();
        _historyGridColumn2 = new DataGridViewTextBoxColumn();
        _historyGridColumn3 = new DataGridViewCheckBoxColumn();
        _historyGridColumn4 = new DataGridViewCheckBoxColumn();
        _qrColumn = new DataGridViewTextBoxColumn();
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
        _historyGrid.Location = new Point(12, 424);
        _historyGrid.Size = new Size(1878, 452);
        _previousProducts.Text = "‹";
        _previousProducts.AccessibleName = "Предыдущие изделия";
        _previousProducts.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _previousProducts.ForeColor = Color.White;
        _previousProducts.BackColor = Color.FromArgb(32, 92, 164);
        _previousProducts.FlatStyle = FlatStyle.Flat;
        _previousProducts.FlatAppearance.BorderSize = 0;
        _previousProducts.UseVisualStyleBackColor = false;
        _previousProducts.SetBounds(1502, 372, 56, 44);
        _previousProducts.Enabled = false;
        _nextProducts.Text = "›";
        _nextProducts.AccessibleName = "Следующие изделия";
        _nextProducts.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _nextProducts.ForeColor = Color.White;
        _nextProducts.BackColor = Color.FromArgb(32, 92, 164);
        _nextProducts.FlatStyle = FlatStyle.Flat;
        _nextProducts.FlatAppearance.BorderSize = 0;
        _nextProducts.UseVisualStyleBackColor = false;
        _nextProducts.SetBounds(1566, 372, 56, 44);
        _nextProducts.Enabled = false;
        _batches.Location = new Point(12, 8);
        _batches.Size = new Size(1878, 356);
        _batches.Name = "batches";
        _historyHeading.Text = "ПРОДУКЦИЯ";
        _historyHeading.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _historyHeading.ForeColor = Color.FromArgb(32, 44, 60);
        _historyHeading.BackColor = Color.Transparent;
        _historyHeading.AutoSize = false;
        _historyHeading.AutoEllipsis = true;
        _historyHeading.TextAlign = ContentAlignment.MiddleLeft;
        _historyHeading.Location = new Point(12, 372);
        _historyHeading.Size = new Size(1324, 44);
        _historyHeading.Name = "historyHeading";
        _rollCount.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _rollCount.ForeColor = Color.FromArgb(32, 44, 60);
        _rollCount.TextAlign = ContentAlignment.MiddleRight;
        _rollCount.Location = new Point(1344, 372);
        _rollCount.Size = new Size(150, 44);
        _rollCount.Name = "rollCount";
        _historyOpen.Text = "ПРОСМОТР";
        _historyOpen.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _historyOpen.ForeColor = Color.White;
        _historyOpen.BackColor = Color.FromArgb(32, 92, 164);
        _historyOpen.FlatStyle = FlatStyle.Flat;
        _historyOpen.Height = 56;
        _historyOpen.Cursor = Cursors.Hand;
        _historyOpen.UseVisualStyleBackColor = false;
        _historyOpen.FlatAppearance.BorderSize = 0;
        _historyOpen.Location = new Point(1634, 372);
        _historyOpen.Size = new Size(256, 44);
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
        _qrColumn.Name = "QR";
        _qrColumn.HeaderText = "QR";
        _qrColumn.FillWeight = 175F;
        _historyGridColumn3.FillWeight = 72F;
        _historyGrid.Columns.AddRange(new DataGridViewColumn[] { _historyGridColumn0, _historyGridColumn1, _historyGridColumn2, _historyGridColumn3, _historyGridColumn4, _qrColumn });
        _qrColumn.DisplayIndex = 3;
        this.Controls.Add(_historyHeading);
        this.Controls.Add(_rollCount);
        this.Controls.Add(_historyGrid);
        this.Controls.Add(_historyOpen);
        this.Controls.Add(_previousProducts);
        this.Controls.Add(_nextProducts);
        this.Controls.Add(_batches);

        this.Name = "HistoryPage";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        ((System.ComponentModel.ISupportInitialize)_historyGrid).EndInit();
        this.ResumeLayout(false);
    }

    private DataGridView _historyGrid;
    private RoundedButton _previousProducts;
    private RoundedButton _nextProducts;
    private BatchesPanel _batches;
    private Label _historyHeading;
    private Label _rollCount;
    private RoundedButton _historyOpen;
    private DataGridViewTextBoxColumn _historyGridColumn0;
    private DataGridViewTextBoxColumn _historyGridColumn1;
    private DataGridViewTextBoxColumn _historyGridColumn2;
    private DataGridViewCheckBoxColumn _historyGridColumn3;
    private DataGridViewCheckBoxColumn _historyGridColumn4;
    private DataGridViewTextBoxColumn _qrColumn;
}
