// WinForms designer layout for CpuIndicators.

#nullable disable

namespace PackLabelling.WinForms;

partial class CpuIndicators
{
    private void InitializeComponent()
    {
        _mode = new SignalLamp();
        _error = new SignalLamp();
        this.SuspendLayout();
        this.Size = new Size(220, 24);

        _mode.Text = "RUN/STOP";
        _mode.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _mode.Location = new Point(5, 3);
        _mode.Size = new Size(115, 18);
        _mode.Name = "mode";
        _error.Text = "ERROR";
        _error.Alarm = true;
        _error.Font = new Font("Segoe UI", 14F, FontStyle.Regular, GraphicsUnit.Pixel);
        _error.Location = new Point(120, 3);
        _error.Size = new Size(95, 18);
        _error.Name = "error";

        this.Controls.Add(_mode);
        this.Controls.Add(_error);

        this.AutoScaleMode = AutoScaleMode.None;
        this.Name = "CpuIndicators";
        this.ResumeLayout(false);
    }

    private SignalLamp _mode;
    private SignalLamp _error;
}
