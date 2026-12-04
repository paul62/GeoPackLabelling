// WinForms designer layout for ServicePage.

#nullable disable

namespace PackLabelling.WinForms;

partial class ServicePage
{
    private void InitializeComponent()
    {
        _serviceState = new Label();
        _startService = new RoundedButton();
        _plcExchange = new RoundedButton();
        _applicatorJournals = new RoundedButton();
        _plcDb = new RoundedButton();
        _serviceList = new TableLayoutPanel();
        _winderService = new LineSignalsPanel();
        _palletizerService = new LineSignalsPanel();
        _applicator1 = new ServiceEquipmentCard();
        _applicator2 = new ServiceEquipmentCard();
        _applicator3 = new ServiceEquipmentCard();
        _serviceList.SuspendLayout();
        this.SuspendLayout();
        this.Size = new Size(1902, 888);

        _serviceState.Text = "ОБОРУДОВАНИЕ";
        _serviceState.Font = new Font("Segoe UI", 24F, FontStyle.Regular, GraphicsUnit.Pixel);
        _serviceState.ForeColor = Color.FromArgb(32, 44, 60);
        _serviceState.BackColor = Color.Transparent;
        _serviceState.AutoSize = false;
        _serviceState.AutoEllipsis = true;
        _serviceState.TextAlign = ContentAlignment.MiddleLeft;
        _serviceState.Location = new Point(12, 6);
        _serviceState.Size = new Size(1632, 40);
        _serviceState.Name = "serviceState";
        _startService.Text = "ЗАПУСТИТЬ СЛУЖБУ";
        _startService.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _startService.ForeColor = Color.White;
        _startService.BackColor = Color.FromArgb(32, 92, 164);
        _startService.FlatStyle = FlatStyle.Flat;
        _startService.Height = 56;
        _startService.Cursor = Cursors.Hand;
        _startService.UseVisualStyleBackColor = false;
        _startService.FlatAppearance.BorderSize = 0;
        _startService.Location = new Point(1648, 6);
        _startService.Size = new Size(242, 40);
        _startService.Name = "startService";
        _plcExchange.Text = "Обмен с ПЛК";
        _plcExchange.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _plcExchange.ForeColor = Color.White;
        _plcExchange.BackColor = Color.FromArgb(32, 92, 164);
        _plcExchange.FlatStyle = FlatStyle.Flat;
        _plcExchange.Height = 56;
        _plcExchange.Cursor = Cursors.Hand;
        _plcExchange.UseVisualStyleBackColor = false;
        _plcExchange.FlatAppearance.BorderSize = 0;
        _plcExchange.Location = new Point(1524, 836);
        _plcExchange.Size = new Size(202, 40);
        _plcExchange.Name = "plcExchange";
        _applicatorJournals.Text = "Журналы аппликаторов";
        _applicatorJournals.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _applicatorJournals.ForeColor = Color.White;
        _applicatorJournals.BackColor = Color.FromArgb(32, 92, 164);
        _applicatorJournals.FlatStyle = FlatStyle.Flat;
        _applicatorJournals.Height = 56;
        _applicatorJournals.Cursor = Cursors.Hand;
        _applicatorJournals.UseVisualStyleBackColor = false;
        _applicatorJournals.FlatAppearance.BorderSize = 0;
        _applicatorJournals.Location = new Point(1272, 836);
        _applicatorJournals.Size = new Size(240, 40);
        _applicatorJournals.Name = "applicatorJournals";
        _plcDb.Text = "ДАННЫЕ DB";
        _plcDb.Font = new Font("Segoe UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
        _plcDb.ForeColor = Color.White;
        _plcDb.BackColor = Color.FromArgb(32, 92, 164);
        _plcDb.FlatStyle = FlatStyle.Flat;
        _plcDb.Height = 56;
        _plcDb.Cursor = Cursors.Hand;
        _plcDb.UseVisualStyleBackColor = false;
        _plcDb.FlatAppearance.BorderSize = 0;
        _plcDb.Location = new Point(1738, 836);
        _plcDb.Size = new Size(152, 40);
        _plcDb.Name = "plcDb";
        _serviceList.AutoScroll = false;
        _serviceList.ColumnCount = 3;
        _serviceList.RowCount = 1;
        _serviceList.GrowStyle = TableLayoutPanelGrowStyle.FixedSize;
        _serviceList.BackColor = Color.FromArgb(241, 244, 248);
        _serviceList.Name = "ServiceApplicators";
        _serviceList.Location = new Point(6, 186);
        _serviceList.Size = new Size(1890, 344);
        _winderService.Caption = "ПЛК НАМОТЧИКА";
        _winderService.Name = "WinderServiceZone";
        _winderService.Location = new Point(9, 52);
        _winderService.Size = new Size(939, 128);
        _palletizerService.Caption = "ПЛК ПАЛЛЕТАЙЗЕРА";
        _palletizerService.Name = "PalletizerServiceZone";
        _palletizerService.Location = new Point(954, 52);
        _palletizerService.Size = new Size(939, 128);
        _applicator1.Dock = DockStyle.Fill;
        _applicator1.Margin = new Padding(3);
        _applicator1.Caption = "ПЛК АППЛИКАТОРА РУЛОНА";
        _applicator1.Name = "ServiceПЛКАППЛИКАТОРАРУЛОНА";
        _applicator2.Dock = DockStyle.Fill;
        _applicator2.Margin = new Padding(3);
        _applicator2.Caption = "ПЛК АППЛИКАТОРА ПОДДОНА 1";
        _applicator2.Name = "ServiceПЛКАППЛИКАТОРАПОДДОНА1";
        _applicator3.Dock = DockStyle.Fill;
        _applicator3.Margin = new Padding(3);
        _applicator3.Caption = "ПЛК АППЛИКАТОРА ПОДДОНА 2";
        _applicator3.Name = "ServiceПЛКАППЛИКАТОРАПОДДОНА2";

        _serviceList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333332F));
        _serviceList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333332F));
        _serviceList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333332F));
        _serviceList.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _serviceList.Controls.Add(_applicator1, 0, 0);
        _serviceList.Controls.Add(_applicator2, 1, 0);
        _serviceList.Controls.Add(_applicator3, 2, 0);
        this.Controls.Add(_serviceState);
        this.Controls.Add(_winderService);
        this.Controls.Add(_palletizerService);
        this.Controls.Add(_serviceList);
        this.Controls.Add(_applicatorJournals);
        this.Controls.Add(_plcExchange);
        this.Controls.Add(_plcDb);
        this.Controls.Add(_startService);

        this.Name = "ServicePage";
        this.AutoScaleMode = AutoScaleMode.None;
        this.BackColor = Color.FromArgb(241, 244, 248);
        _serviceList.ResumeLayout(false);
        this.ResumeLayout(false);
        _serviceList.PerformLayout();
    }

    private Label _serviceState;
    private RoundedButton _startService;
    private RoundedButton _plcExchange;
    private RoundedButton _applicatorJournals;
    private RoundedButton _plcDb;
    private TableLayoutPanel _serviceList;
    private LineSignalsPanel _winderService;
    private LineSignalsPanel _palletizerService;
    private ServiceEquipmentCard _applicator1;
    private ServiceEquipmentCard _applicator2;
    private ServiceEquipmentCard _applicator3;
}
