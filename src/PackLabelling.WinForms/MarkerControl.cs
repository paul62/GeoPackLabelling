using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class MarkerControl : BorderPanel {
    private readonly MarkerId _id;
    private readonly Label _title=Theme.Label("",20),_phase=Theme.Label("Ожидание",18),
        _printer=Theme.Label("● ПРИНТЕР: НЕТ СВЯЗИ",18),_applicator=Theme.Label("● АППЛИКАТОР: НЕТ СВЯЗИ",18);
    private readonly Button _print=Theme.Button("ПЕЧАТЬ"),_apply=Theme.Button("НАНЕСЕНИЕ"),_reset=Theme.Button("СБРОС");
    private readonly ToolTip _notes=new();
    public Func<MarkerId,CommandKind,Task>? Command;
    public MarkerControl(MarkerId id) {
        _id=id;Name="Marker"+id;BackColor=Theme.Card;
        _title.Text=id switch{MarkerId.Roll=>"МАРКИРАТОР РУЛОНА",MarkerId.PalletSide1=>"МАРКИРАТОР ПОДДОНА 1",_=>"МАРКИРАТОР ПОДДОНА 2"};
        _phase.TextAlign=ContentAlignment.MiddleRight;
        Controls.AddRange([_title,_phase,_printer,_applicator,_print,_apply,_reset]);
        _print.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Print);};
        _apply.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Apply);};
        _reset.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Reset);};
    }
    public void SetView(MarkerView? v,bool manual,bool hasUnit,bool serviceOnline,bool plcRunning,bool markingEnabled=true,bool productMatches=true) {
        _phase.Text=!serviceOnline?"Нет связи":!markingEnabled?"Отключено":v?.Error is not null?"Ошибка":v?.Phase??"Ожидание";
        _phase.ForeColor=v?.Error is not null?Theme.Red:v?.Busy==true?Color.DarkOrange:Theme.Muted;
        string printer=serviceOnline?v?.Printer??"Нет связи":"Нет связи";
        string applicator=serviceOnline?v?.Applicator??"Нет связи":"Нет связи";
        _printer.Text="● ПРИНТЕР: "+printer.ToUpperInvariant();_applicator.Text="● АППЛИКАТОР: "+applicator.ToUpperInvariant();
        _printer.ForeColor=!serviceOnline?Theme.Muted:v?.Error is not null?Theme.Red:printer=="Готов"?Theme.Green:Color.DarkOrange;
        _applicator.ForeColor=!serviceOnline?Theme.Muted:plcRunning&&applicator is ("Готов" or "Отпечаток готов")?Theme.Green:applicator=="Ошибка"?Theme.Red:Color.DarkOrange;
        _notes.SetToolTip(_title,v?.Error??v?.Phase??"Нет связи со службой");_notes.SetToolTip(_phase,v?.Error??v?.Phase);
        bool enabled=markingEnabled&&manual&&serviceOnline&&plcRunning&&v is {Busy:false}&&applicator!="Нет связи";
        _print.Enabled=enabled&&productMatches&&hasUnit&&v is {CanApply:false,Error:null}&&applicator=="Готов";
        _apply.Enabled=enabled&&v?.CanApply==true;_reset.Enabled=enabled&&v?.CanApply!=true;
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        _title.SetBounds(12,12,Math.Max(1,Width-204),24);_phase.SetBounds(Math.Max(12,Width-186),12,174,24);
        _printer.SetBounds(12,42,Math.Max(1,Width/2-18),24);
        _applicator.SetBounds(Width/2+6,42,Math.Max(1,Width/2-18),24);
        int column=Math.Max(1,(Width-24)/3);
        _print.SetBounds(6,72,column,56);_apply.SetBounds(12+column,72,column,56);_reset.SetBounds(18+2*column,72,column,56);
    }
    internal object LayoutDescription()=>new {name=Name,bounds=Bounds,buttons=new[]{_print,_apply,_reset}.Select(b=>new{b.Text,b.Bounds}).ToArray()};
    internal void CheckLayout() {
        var buttons=new[]{_print,_apply,_reset};
        if(_title.Left!=12||_title.Top!=12||_printer.Left!=12||_apply.Top-_printer.Bottom!=6)
            throw new InvalidOperationException("Marker captions must have 12px insets and remain clear of the buttons.");
        if(buttons.Any(b=>b.Height!=56||b.Width!=buttons[0].Width||!ClientRectangle.Contains(b.Bounds))||
            !buttons.Select(b=>b.Text).SequenceEqual(new[]{"ПЕЧАТЬ","НАНЕСЕНИЕ","СБРОС"}))throw new InvalidOperationException("Marker control geometry differs.");
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}



