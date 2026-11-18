using System.Drawing.Drawing2D;
using System.ComponentModel;
namespace PackLabelling.WinForms;

internal sealed class SignalLamp : Control {
    private bool? _active;
    private bool _dimmed;
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Alarm {get;init;}
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool? Active {
        get=>_active;
        set {if(_active==value)return;_active=value;AccessibleDescription=value switch{true=>"Сигнал включён",false=>"Сигнал выключен",_=>"Состояние неизвестно"};Invalidate();}
    }
    internal Color LampColor=>_active switch{true when !_dimmed=>Alarm?Theme.Red:Theme.Green,null=>Color.DarkOrange,_=>Color.FromArgb(160,160,160)};
    internal void SetBlinkPhase(bool dimmed) {
        if(_dimmed==dimmed)return;
        _dimmed=dimmed;
        if(_active==true)Invalidate();
    }
    public SignalLamp() {
        Font=Theme.Font(16);ForeColor=Theme.Ink;BackColor=Theme.Widget;AccessibleRole=AccessibleRole.Indicator;
        AccessibleDescription="Состояние неизвестно";TabStop=false;
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        var lamp=new Rectangle(1,Math.Max(1,(Height-18)/2),18,18);
        using var fill=new SolidBrush(LampColor);using var edge=new Pen(Theme.Muted);
        g.FillEllipse(fill,lamp);g.DrawEllipse(edge,lamp);
        if(_active is null)TextRenderer.DrawText(g,"?",Font,lamp,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        string state=_active switch{true=>"ВКЛ",false=>"ВЫКЛ",_=>"—"};
        TextRenderer.DrawText(g,(string.IsNullOrWhiteSpace(Text)?"":Text+": ")+state,Font,new Rectangle(26,0,Math.Max(1,Width-26),Height),ForeColor,
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
    }
    internal static void CheckStates() {
        using var lamp=new SignalLamp{Text="Вакуум",Size=new(240,28)};
        var colors=new HashSet<int>();
        foreach(bool? active in new bool?[]{true,false,null}) {
            lamp.Active=active;colors.Add(lamp.LampColor.ToArgb());using var bitmap=new Bitmap(lamp.Width,lamp.Height);lamp.DrawToBitmap(bitmap,lamp.ClientRectangle);
            int pixels=0;for(int y=5;y<23;y++)for(int x=3;x<18;x++)if(bitmap.GetPixel(x,y).ToArgb()==lamp.LampColor.ToArgb())pixels++;
            if(pixels<12)throw new InvalidOperationException("A signal lamp did not render its actual state colour.");
        }
        if(colors.Count!=3||lamp.AccessibleDescription!="Состояние неизвестно")throw new InvalidOperationException("Unknown, off and on signal states are indistinguishable.");
        using var alarm=new SignalLamp{Text="ERROR",Alarm=true,Active=true};
        alarm.SetBlinkPhase(true);
        if(alarm.LampColor==Theme.Red||alarm.Active!=true)throw new InvalidOperationException("Blinking altered the alarm state.");
        alarm.SetBlinkPhase(false);
        if(alarm.LampColor!=Theme.Red)throw new InvalidOperationException("The active alarm did not light up in the next blink phase.");
    }
}
