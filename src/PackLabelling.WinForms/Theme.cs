using System.Drawing.Drawing2D;
namespace PackLabelling.WinForms;
internal static class Theme {
    public static readonly Color Ink=ColorTranslator.FromHtml("#252525"),Muted=ColorTranslator.FromHtml("#555555"),
        Canvas=ColorTranslator.FromHtml("#d7d7d7"),Edge=ColorTranslator.FromHtml("#9a9a9a"),Blue=ColorTranslator.FromHtml("#827eff"),
        BlueFill=ColorTranslator.FromHtml("#a29fff"),Green=ColorTranslator.FromHtml("#419651"),Red=Color.FromArgb(180,45,45),
        Header=ColorTranslator.FromHtml("#555555"),Card=ColorTranslator.FromHtml("#cecece");
    public static Font Font(int pixels,bool bold=false)=>new("Segoe UI",pixels,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    public static Label Label(string text,int size=18,bool bold=false)=>new() {
        Text=text,Font=Font(size,bold),ForeColor=Ink,BackColor=Color.Transparent,AutoSize=false,AutoEllipsis=true,
        TextAlign=ContentAlignment.MiddleLeft
    };
    public static Label Value(string text)=>new RoundedValue{Text=text,Font=Font(24),ForeColor=Color.White,BackColor=Blue,
        AutoEllipsis=true,TextAlign=ContentAlignment.MiddleCenter};
    public static Button Button(string text)=>new RoundedButton {
        Text=text,Font=Font(22),ForeColor=Color.White,BackColor=Blue,FlatStyle=FlatStyle.Flat,Height=56,
        Cursor=Cursors.Hand,UseVisualStyleBackColor=false,FlatAppearance={BorderSize=0}
    };
    public static GraphicsPath Outline(Rectangle bounds,int radius=8) {
        var path=new GraphicsPath();if(bounds.Width<2||bounds.Height<2)return path;
        int d=Math.Min(radius*2,Math.Min(bounds.Width,bounds.Height));
        path.AddArc(bounds.X,bounds.Y,d,d,180,90);path.AddArc(bounds.Right-d,bounds.Y,d,d,270,90);
        path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);path.AddArc(bounds.X,bounds.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
    public static void Round(Control control) {
        if(control.Width<2||control.Height<2)return;
        using var path=Outline(new(0,0,control.Width,control.Height));var previous=control.Region;
        control.Region=new Region(path);previous?.Dispose();
    }
}
internal sealed class RoundedButton : Button {
    private bool _hover;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool TabMode {get;set;}
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool TabSelected {get;set;}
    public RoundedButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    protected override void OnMouseEnter(EventArgs e){_hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){_hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));
        using var fill=new SolidBrush(!Enabled?Color.FromArgb(189,189,189):_hover?Theme.BlueFill:BackColor);
        using var edge=new Pen(Theme.Edge);e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(edge,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Enabled?ForeColor:Color.FromArgb(105,105,105),
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if(TabMode&&TabSelected){using var accent=new SolidBrush(Theme.Blue);e.Graphics.FillRectangle(accent,6,Height-4,Math.Max(1,Width-12),4);}
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-6,-6));
    }
}
internal sealed class RoundedValue : Label {
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Parent?.BackColor??Theme.Canvas);}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));using var fill=new SolidBrush(BackColor);using var edge=new Pen(Theme.Edge);
        e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(edge,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
    }
}
internal class BorderPanel : Panel {
    public BorderPanel(){DoubleBuffered=true;BackColor=Theme.Canvas;Padding=new(6);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));using var pen=new Pen(Theme.Edge);e.Graphics.DrawPath(pen,path);
    }
}
