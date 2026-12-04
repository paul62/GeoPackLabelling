// WinForms designer layout for LineStatusCard.

#nullable disable

namespace PackLabelling.WinForms;

partial class LineStatusCard
{
    private void InitializeComponent()
    {
        _connection = new Label();
        _ekn = new Label();
        _cpu = new CpuIndicators();
        _prepare = new SignalLamp();
        _apply = new SignalLamp();
        _title = new Label();
        this.SuspendLayout();
        this.Size = new Size(256, 90);

        _connection.Text = "НЕТ СВЯЗИ";
        _connection.Font = new Font("Segoe UI", 14F, FontStyle.Bold, GraphicsUnit.Pixel);
        _connection.ForeColor = Color.FromArgb(32, 44, 60);
        _connection.BackColor = Color.Transparent;
        _connection.AutoSize = false;
        _connection.AutoEllipsis = true;
        _connection.TextAlign = ContentAlignment.MiddleLeft;
        _connection.Location = new Point(8, 19);
        _connection.Size = new Size(110, 18);
        _connection.Name = "connection";
        _ekn.Text = "EKN: —";
        _ekn.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _ekn.ForeColor = Color.FromArgb(32, 44, 60);
        _ekn.BackColor = Color.Transparent;
        _ekn.AutoSize = false;
        _ekn.AutoEllipsis = true;
        _ekn.TextAlign = ContentAlignment.MiddleRight;
        _ekn.Location = new Point(124, 19);
        _ekn.Size = new Size(124, 18);
        _ekn.Name = "ekn";
        _cpu.Location = new Point(8, 37);
        _cpu.Size = new Size(240, 24);
        _cpu.Name = "cpu";
        _prepare.Text = "Подготовка";
        _prepare.AccessibleName = "Запрос подготовки";
        _prepare.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _prepare.Location = new Point(8, 63);
        _prepare.Size = new Size(117, 18);
        _prepare.Name = "prepare";
        _apply.Text = "Наклеивание";
        _apply.AccessibleName = "Запрос наклеивания";
        _apply.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _apply.Location = new Point(131, 63);
        _apply.Size = new Size(117, 18);
        _apply.Name = "apply";
        _title.Text = "ПЛК ЛИНИИ";
        _title.Font = new Font("Segoe UI", 13F, FontStyle.Bold, GraphicsUnit.Pixel);
        _title.ForeColor = Color.FromArgb(32, 44, 60);
        _title.BackColor = Color.Transparent;
        _title.AutoSize = false;
        _title.AutoEllipsis = true;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Location = new Point(8, 2);
        _title.Size = new Size(240, 16);
        _title.Name = "title";

        this.Controls.Add(_title);
        this.Controls.Add(_connection);
        this.Controls.Add(_ekn);
        this.Controls.Add(_cpu);
        this.Controls.Add(_prepare);
        this.Controls.Add(_apply);

        this.AutoScaleMode = AutoScaleMode.None;
        this.Name = "LineStatusCard";
        this.ResumeLayout(false);
    }

    private Label _connection;
    private Label _ekn;
    private CpuIndicators _cpu;
    private SignalLamp _prepare;
    private SignalLamp _apply;
    private Label _title;
}
