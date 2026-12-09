using System.Drawing.Drawing2D;

namespace PackLabelling.WinForms;

internal enum StatusGlyph { Service, Mode, LocalDatabase, RemoteDatabase, Synchronization }
internal sealed class StatusIndicator:Control {
    private StatusGlyph _glyph;
    private readonly ToolTip _hint=new();
    private Color _color=Color.DarkOrange;
    public StatusIndicator()
    {
        DoubleBuffered = true;
        AccessibleRole = AccessibleRole.Indicator;
        Glyph = StatusGlyph.Service;
    }

    [System.ComponentModel.DefaultValue(StatusGlyph.Service)]
    public StatusGlyph Glyph
    {
        get => _glyph;
        set
        {
            _glyph = value;
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, value == StatusGlyph.Service);
            Cursor = value == StatusGlyph.Service ? Cursors.Hand : Cursors.Default;
            AccessibleName = value switch
            {
                StatusGlyph.Service => "Служба",
                StatusGlyph.Mode => "Режим",
                StatusGlyph.LocalDatabase => "Локальная база",
                StatusGlyph.Synchronization => "Синхронизация",
                _ => "БД ERP"
            };
            Invalidate();
        }
    }

    internal void ShowState(string description,Color color) {
        if(AccessibleDescription!=description) {
            AccessibleDescription=description;
            _hint.SetToolTip(this,description);
        }
        if(_color==color)return;
        _color=color;Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(_color,2);using var fill=new SolidBrush(_color);
        int x=(Width-24)/2,y=(Height-24)/2;
        if(_glyph==StatusGlyph.Service) {
            g.DrawRectangle(pen,x,y,24,24);g.FillEllipse(fill,x+4,y+5,4,4);g.DrawLine(pen,x+12,y+7,x+20,y+7);
            g.FillEllipse(fill,x+4,y+15,4,4);g.DrawLine(pen,x+12,y+17,x+20,y+17);
        } else if(_glyph==StatusGlyph.Mode) {
            g.DrawEllipse(pen,x,y,24,24);g.FillPolygon(fill,[new Point(x+9,y+6),new Point(x+19,y+12),new Point(x+9,y+18)]);
        } else if(_glyph==StatusGlyph.Synchronization) {
            g.DrawArc(pen,x+3,y+3,18,18,205,130);
            g.DrawArc(pen,x+3,y+3,18,18,25,130);
            g.FillPolygon(fill,[new Point(x+21,y+8),new Point(x+15,y+7),new Point(x+20,y+2)]);
            g.FillPolygon(fill,[new Point(x+3,y+16),new Point(x+9,y+17),new Point(x+4,y+22)]);
        } else {
            g.DrawEllipse(pen,x,y,24,8);g.DrawLine(pen,x,y+4,x,y+20);g.DrawLine(pen,x+24,y+4,x+24,y+20);
            g.DrawArc(pen,x,y+16,24,8,0,180);
            if(_glyph==StatusGlyph.LocalDatabase)g.FillRectangle(fill,x+9,y+11,6,6);
            else {g.DrawLine(pen,x+5,y+13,x+19,y+13);g.DrawLine(pen,x+15,y+9,x+19,y+13);g.DrawLine(pen,x+15,y+17,x+19,y+13);}
        }
    }
    protected override void Dispose(bool disposing){if(disposing)_hint.Dispose();base.Dispose(disposing);}
}
