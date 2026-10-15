using System.Drawing.Drawing2D;
namespace PackLabelling.WinForms;
internal static class Theme {
    public static readonly Color Ink=ColorTranslator.FromHtml("#202d3c"),Muted=ColorTranslator.FromHtml("#5e6b7b"),
        Canvas=ColorTranslator.FromHtml("#e9eef4"),Edge=ColorTranslator.FromHtml("#d3dce7"),Blue=ColorTranslator.FromHtml("#1559b7"),
        BlueFill=ColorTranslator.FromHtml("#edf4ff"),Green=ColorTranslator.FromHtml("#216d47"),Red=Color.FromArgb(180,45,45);
    public static Font Font(int pixels,bool bold=false)=>new("Segoe UI",pixels,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    public static Label Label(string text,int size=20,bool bold=false)=>new() {
        Text=text,Font=Font(size,bold),ForeColor=Ink,BackColor=Color.Transparent,AutoSize=false,AutoEllipsis=true,
        TextAlign=ContentAlignment.MiddleLeft
    };
    public static Button Button(string text)=>new() {
        Text=text,Font=Font(20),ForeColor=Ink,BackColor=Color.White,FlatStyle=FlatStyle.Flat,Height=54,
        Cursor=Cursors.Hand,UseVisualStyleBackColor=false,
        FlatAppearance={BorderColor=Edge,BorderSize=1,MouseOverBackColor=BlueFill}
    };
}
internal sealed class BorderPanel : Panel {
    public BorderPanel(){DoubleBuffered=true;BackColor=Color.White;Padding=new(16);}
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        using var pen=new Pen(Theme.Edge);
        e.Graphics.DrawRectangle(pen,0,0,Width-1,Height-1);
    }
}
