#nullable disable

namespace PackLabelling.WinForms;

partial class PreviewPrinterForm {
    private ComboBox _printers;
    private RoundedButton _print;
    private RoundedButton _cancel;

    private void InitializeComponent() {
        _printers=new ComboBox();
        _print=new RoundedButton();
        _cancel=new RoundedButton();
        SuspendLayout();
        ClientSize=new Size(480,116);
        Text="Принтер";
        StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        AutoScaleMode=AutoScaleMode.None;
        MinimizeBox=false;
        MaximizeBox=false;
        ShowInTaskbar=false;
        _printers.AccessibleName="Принтер";
        _printers.DropDownStyle=ComboBoxStyle.DropDownList;
        _printers.Font=new Font("Segoe UI",18F,FontStyle.Regular,GraphicsUnit.Pixel);
        _printers.Location=new Point(12,12);
        _printers.Size=new Size(456,32);
        _print.Text="Печать";
        _print.Location=new Point(12,57);
        _print.Size=new Size(224,46);
        _print.Font=new Font("Segoe UI",18F,FontStyle.Regular,GraphicsUnit.Pixel);
        _print.BackColor=Color.FromArgb(32,92,164);
        _print.ForeColor=Color.White;
        _print.DialogResult=DialogResult.OK;
        _cancel.Text="Отмена";
        _cancel.Location=new Point(244,57);
        _cancel.Size=new Size(224,46);
        _cancel.Font=new Font("Segoe UI",18F,FontStyle.Regular,GraphicsUnit.Pixel);
        _cancel.BackColor=Color.FromArgb(32,92,164);
        _cancel.ForeColor=Color.White;
        _cancel.DialogResult=DialogResult.Cancel;
        Controls.Add(_printers);
        Controls.Add(_print);
        Controls.Add(_cancel);
        AcceptButton=_print;
        CancelButton=_cancel;
        ResumeLayout(false);
    }
}
