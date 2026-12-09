using System.Drawing.Drawing2D;
namespace PackLabelling.WinForms;
internal static class Theme {
    public static readonly Color Ink=ColorTranslator.FromHtml("#202c3c"),Muted=ColorTranslator.FromHtml("#516176"),
        Canvas=ColorTranslator.FromHtml("#eef2f7"),Edge=ColorTranslator.FromHtml("#cdd7e3"),Blue=ColorTranslator.FromHtml("#205ca4"),
        BlueFill=ColorTranslator.FromHtml("#edf5ff"),Green=ColorTranslator.FromHtml("#23734c"),Red=ColorTranslator.FromHtml("#b42d2d"),
        Header=ColorTranslator.FromHtml("#22354b"),Card=Color.White;
    public static readonly Color Widget=ColorTranslator.FromHtml("#f6f8fb"),InactiveTab=ColorTranslator.FromHtml("#334960"),ButtonHover=ColorTranslator.FromHtml("#174a85"),PreviewCanvas=ColorTranslator.FromHtml("#dce4ee");
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control,object> Styled=new();
    public static void Install()=>Application.Idle+=(_,_)=>{foreach(Form form in Application.OpenForms)Apply(form);};
    internal static void Apply(Control control) {
        if(Styled.TryGetValue(control,out _))return;Styled.Add(control,new());
        if(control.BackColor==SystemColors.Control)control.BackColor=Canvas;
        if(control is DataGridView grid) {
            grid.BackgroundColor=Widget;grid.GridColor=Edge;grid.EnableHeadersVisualStyles=false;
            grid.DefaultCellStyle.BackColor=Widget;grid.DefaultCellStyle.ForeColor=Ink;grid.DefaultCellStyle.SelectionBackColor=BlueFill;grid.DefaultCellStyle.SelectionForeColor=Ink;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Canvas;grid.ColumnHeadersDefaultCellStyle.ForeColor=Muted;grid.RowHeadersDefaultCellStyle.BackColor=Canvas;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=BlueFill;grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Ink;
        }else if(control is TextBoxBase or ComboBox or NumericUpDown or ListBox){control.BackColor=Widget;control.ForeColor=Ink;}
        control.ControlAdded+=(_,e)=>{if(e.Control is {} child)Apply(child);};
        foreach(Control child in control.Controls)Apply(child);
    }
    public static Font Font(int pixels,bool bold=false)=>new("Segoe UI",pixels,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    internal static Font ActionFont { get; } = Font(18);
    public static Label Label(string text,int size=18,bool bold=false)=>new() {
        Text=text,Font=Font(size,bold),ForeColor=Ink,BackColor=Color.Transparent,AutoSize=false,AutoEllipsis=true,
        TextAlign=ContentAlignment.MiddleLeft
    };
    public static Label Value(string text)=>new RoundedValue{Text=text,Font=Font(24),ForeColor=Color.White,BackColor=Blue,
        AutoEllipsis=true,TextAlign=ContentAlignment.MiddleCenter};
    public static RoundedButton Button(string text)=>new() {
        Text=text,Font=ActionFont,ForeColor=Color.White,BackColor=Blue,FlatStyle=FlatStyle.Flat,Height=56,
        Cursor=Cursors.Hand,UseVisualStyleBackColor=false,FlatAppearance={BorderSize=0}
    };
    public static GraphicsPath Outline(Rectangle bounds,int radius=8) {
        var path=new GraphicsPath();if(bounds.Width<2||bounds.Height<2)return path;
        int d=Math.Min(radius*2,Math.Min(bounds.Width,bounds.Height));
        path.AddArc(bounds.X,bounds.Y,d,d,180,90);path.AddArc(bounds.Right-d,bounds.Y,d,d,270,90);
        path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);path.AddArc(bounds.X,bounds.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
    internal static Color NavigationFill(bool selected,bool hovered=false)=>selected?Canvas:hovered?ButtonHover:InactiveTab;
    public static void Round(Control control) {
        if(control.Width<2||control.Height<2)return;
        using var path=Outline(new(0,0,control.Width,control.Height));var previous=control.Region;
        control.Region=new Region(path);previous?.Dispose();
    }
}
internal sealed class RoundedButton : Button {
    private bool _hover;
    private Color? _activityColor;
    internal void ShowActivity(Color? color) {
        if(_activityColor==color)return;
        _activityColor=color;Invalidate();
    }
    public RoundedButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);}
    protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
    protected override void OnMouseEnter(EventArgs e){_hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){_hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaintBackground(PaintEventArgs e) {
        using var background=new SolidBrush(Parent?.BackColor??Theme.Canvas);
        e.Graphics.FillRectangle(background,ClientRectangle);
    }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Theme.Outline(new(0,0,Width-1,Height-1));
        Color hover=FlatAppearance.MouseOverBackColor.IsEmpty?Theme.ButtonHover:FlatAppearance.MouseOverBackColor;
        using var fill=new SolidBrush(_activityColor??(!Enabled?Theme.Edge:_hover?hover:BackColor));
        using var edge=new Pen(Theme.Edge);e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(edge,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,Rectangle.Inflate(ClientRectangle,-4,-2),Enabled||_activityColor.HasValue?ForeColor:Color.FromArgb(105,105,105),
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


internal class RoundedCard : UserControl
{
    public RoundedCard()
    {
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Widget;
        Padding = new Padding(12);
        TabStop = false;
        DoubleBuffered = true;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Theme.Round(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Outline(new Rectangle(0, 0, Width - 1, Height - 1));
        using var pen = new Pen(Theme.Edge);
        e.Graphics.DrawPath(pen, path);
    }
}

internal sealed class NavigationTab : Button {
    private bool _selected,_hover;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Selected {get=>_selected;set{if(_selected==value)return;_selected=value;Invalidate();}}
    public NavigationTab() : this("") { }

    public NavigationTab(string text) {
        Text=text;Font=Theme.ActionFont;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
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
        using var fill=new SolidBrush(Theme.NavigationFill(_selected,_hover));
        e.Graphics.FillPath(fill,path);
        TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,!Enabled?Color.Silver:_selected?Theme.Ink:Color.White,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-8,-8));
    }
    internal void CheckTopCorners() {
        using var bitmap=new Bitmap(Width,Height);
        DrawToBitmap(bitmap,ClientRectangle);
        int background=(Parent?.BackColor??Theme.Header).ToArgb();
        int fill=bitmap.GetPixel(Width/2,3).ToArgb();
        if(fill==background||bitmap.GetPixel(0,0).ToArgb()!=background||bitmap.GetPixel(Width-1,0).ToArgb()!=background||
            bitmap.GetPixel(2,Height-3).ToArgb()!=fill||bitmap.GetPixel(Width-3,Height-3).ToArgb()!=fill)
            throw new InvalidOperationException("Tab corners must be rounded at the top and square at the bottom.");
    }
}

