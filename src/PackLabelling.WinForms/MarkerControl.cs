using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class MarkerControl : Panel {
    private readonly bool _vertical;
    private readonly MarkerId _id;
    private readonly Label _title=Theme.Label("",24,true),_side=Theme.Label("",18),
        _phase=Theme.Label("Ожидание",20),_printer=Theme.Label("Принтер: Нет связи",19),
        _applicator=Theme.Label("Аппликатор: Нет связи",19);
    private readonly Button _print=Theme.Button("Печать"),_apply=Theme.Button("Нанесение"),_reset=Theme.Button("Сброс");
    public Func<MarkerId,CommandKind,Task>? Command;
    public MarkerControl(MarkerId id,bool vertical) {
        _id=id;_vertical=vertical;DoubleBuffered=true;BackColor=Color.White;
        _side.ForeColor=Theme.Muted;_phase.TextAlign=ContentAlignment.MiddleCenter;
        Controls.AddRange([_title,_side,_phase,_printer,_applicator,_print,_apply,_reset]);
        _print.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Print);};
        _apply.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Apply);};
        _reset.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Reset);};
    }
    public void SetView(MarkerView v,bool manual,bool hasUnit) {
        _title.Text=v.Title;_side.Text=v.Side;_phase.Text=v.Phase;
        _phase.BackColor=v.Error is not null?Color.MistyRose:v.Busy?Theme.BlueFill:Theme.Canvas;
        _phase.ForeColor=v.Error is not null?Theme.Red:v.Busy?Theme.Blue:Theme.Muted;
        _printer.Text="Принтер: "+v.Printer;_applicator.Text="Аппликатор: "+v.Applicator;
        _printer.ForeColor=v.Error is not null?Theme.Red:v.Printer=="Готов"?Theme.Green:Theme.Blue;
        _applicator.ForeColor=v.Applicator=="Готов"?Theme.Green:v.Applicator=="Ошибка"?Theme.Red:Theme.Muted;
        bool enabled=manual&&!v.Busy&&v.Applicator!="Нет связи";
        _print.Enabled=enabled&&hasUnit&&!v.CanApply&&v.Error is null&&v.Applicator=="Готов";
        _apply.Enabled=enabled&&v.CanApply;_reset.Enabled=enabled;
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);int w=Math.Max(0,Width-32);
        _title.SetBounds(16,15,Math.Max(0,w-150),30);
        _phase.SetBounds(Math.Max(16,Width-160),10,144,36);
        if(_vertical) {
            _side.Visible=true;_side.SetBounds(16,48,w,24);
            _printer.SetBounds(16,72,w,25);_applicator.SetBounds(16,100,w,25);
            int rowTop=Math.Max(126,Height-124),column=Math.Max(0,(w-12)/2);
            _print.SetBounds(16,rowTop,w,54);
            _apply.SetBounds(16,rowTop+62,column,54);_reset.SetBounds(28+column,rowTop+62,column,54);
        } else {
            _side.Visible=false;int half=w/2;
            _printer.SetBounds(16,55,half,25);_applicator.SetBounds(16+half,55,half,25);
            int column=Math.Max(0,(w-20)/3);
            _print.SetBounds(16,Height-62,column,54);_apply.SetBounds(26+column,Height-62,column,54);
            _reset.SetBounds(36+column*2,Height-62,w-column*2-20,54);
        }
    }
    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);using var p=new Pen(Theme.Edge);e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);}
}
