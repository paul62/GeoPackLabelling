using System.Drawing.Drawing2D;
namespace PackLabelling.WinForms;
internal static class Theme {
    public static readonly Color Ink=ColorTranslator.FromHtml("#303030"),Muted=ColorTranslator.FromHtml("#555555"),
        Canvas=ColorTranslator.FromHtml("#d7d7d7"),Edge=ColorTranslator.FromHtml("#9a9a9a"),Blue=ColorTranslator.FromHtml("#7974da"),
        BlueFill=ColorTranslator.FromHtml("#a29fff"),Green=ColorTranslator.FromHtml("#419651"),Red=Color.FromArgb(180,45,45),
        Header=ColorTranslator.FromHtml("#505050"),Card=ColorTranslator.FromHtml("#f8f8f8");
    public static readonly Color Widget=ColorTranslator.FromHtml("#ececec"),InactiveTab=ColorTranslator.FromHtml("#707070");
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
    public RoundedButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    protected override void OnMouseEnter(EventArgs e){_hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){_hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));
        using var fill=new SolidBrush(!Enabled?Color.FromArgb(211,211,211):_hover?Theme.BlueFill:BackColor);
        using var edge=new Pen(Theme.Edge);e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(edge,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,Rectangle.Inflate(ClientRectangle,-4,-2),Enabled?ForeColor:Color.FromArgb(105,105,105),
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|(Text.Contains('\n')?TextFormatFlags.WordBreak:TextFormatFlags.SingleLine));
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
    public BorderPanel(){DoubleBuffered=true;BackColor=Theme.Widget;Padding=new(12);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Theme.Round(this);}
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));using var pen=new Pen(Theme.Edge);e.Graphics.DrawPath(pen,path);
    }
}


internal sealed class NavigationTab : Button {
    private bool _selected,_hover;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Selected {get=>_selected;set{if(_selected==value)return;_selected=value;Invalidate();}}
    public NavigationTab(string text) {
        Text=text;Font=Theme.Font(22);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        UseVisualStyleBackColor=false;BackColor=Theme.Header;Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.PageTab;
        SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
    }
    protected override void OnMouseEnter(EventArgs e){_hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){_hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Parent?.BackColor??Theme.Header);}
    protected override void OnPaint(PaintEventArgs e) {
        // Paint the entire rectangle before the rounded shape, including native button corners.
        e.Graphics.Clear(Parent?.BackColor??Theme.Header);
        if(Width<16||Height<16)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=new GraphicsPath();
        path.AddLine(0,Height,0,8);path.AddArc(0,0,16,16,180,90);
        path.AddLine(8,0,Width-9,0);path.AddArc(Width-17,0,16,16,270,90);
        path.AddLine(Width-1,8,Width-1,Height);path.CloseFigure();
        using var fill=new SolidBrush(_selected?Theme.Canvas:_hover?Color.FromArgb(125,125,125):Theme.InactiveTab);
        e.Graphics.FillPath(fill,path);
        if(_selected){using var accent=new SolidBrush(Theme.Blue);e.Graphics.FillRectangle(accent,8,0,Width-16,3);}
        var textBounds=ClientRectangle;if(!_selected)textBounds.Offset(0,-3);
        TextRenderer.DrawText(e.Graphics,Text,Font,textBounds,!Enabled?Color.Silver:_selected?Theme.Ink:Color.White,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-8,-8));
    }
}

