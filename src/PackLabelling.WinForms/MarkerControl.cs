using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class MarkerControl : BorderPanel {
    private readonly MarkerId _id;
    private readonly Label _title=Theme.Label("",20),_phase=Theme.Label("",18),
        _printer=Theme.Label("",18),_applicator=Theme.Label("",18);
    private readonly RoundedButton _print=Theme.Button("ПЕЧАТЬ"),_apply=Theme.Button("НАНЕСЕНИЕ"),_reset=Theme.Button("СБРОС");
    private readonly CpuIndicators _cpu=new();
    private readonly ToolTip _notes=new();
    private bool _printActive,_applyActive,_automatic,_blink;
    public Func<MarkerId,CommandKind,Task>? Command;
    public MarkerControl(MarkerId id) {
        _id=id;Name="Marker"+id;BackColor=Theme.Card;
        _title.Text=id switch{MarkerId.Roll=>"МАРКИРАТОР РУЛОНА",MarkerId.PalletSide1=>"МАРКИРАТОР ПОДДОНА 1",_=>"МАРКИРАТОР ПОДДОНА 2"};
        _phase.TextAlign=ContentAlignment.MiddleRight;
        Controls.AddRange([_title,_phase,_printer,_applicator,_cpu,_print,_apply,_reset]);
        _print.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Print);};
        _apply.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Apply);};
        _reset.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Reset);};
    }
    public void SetView(MarkerView? v,bool manual,bool serviceOnline,PlcView? plc,bool markingEnabled,bool automatic,bool sending) {
        _cpu.SetView(plc,serviceOnline,DateTimeOffset.UtcNow);
        var availability=serviceOnline?v?.Availability:null;
        string printer=!serviceOnline?"Нет связи":availability is null?v?.Printer??"Нет связи":
            availability.Method=="Очередь Windows"?
                (availability.Status==DeviceProbeStatus.Reachable?"Очередь доступна":"Очередь не проверена"):
                DeviceAvailabilityText.Status(availability.Status);
        string applicator=serviceOnline?v?.Applicator??"Нет связи":"Нет связи";
        string phase=!serviceOnline?"Нет связи со службой":!markingEnabled?"Отключено":v?.Error is not null?"Ошибка":v?.Phase??"Ожидание";
        _phase.Text=serviceOnline&&(SameStatus(phase,printer)||SameStatus(phase,applicator))?"":phase;
        _phase.ForeColor=v?.Error is not null?Theme.Red:v?.Busy==true?Color.DarkOrange:Theme.Muted;
        _printer.Text=serviceOnline?"● ПРИНТЕР: "+printer.ToUpperInvariant():"";
        _applicator.Text=serviceOnline?"● АППЛИКАТОР: "+applicator.ToUpperInvariant():"";
        _printer.ForeColor=!serviceOnline?Theme.Muted:availability?.Method!="Очередь Windows"&&availability?.Status is DeviceProbeStatus.Unreachable or DeviceProbeStatus.ProbeError?Theme.Red:
            availability?.Status==DeviceProbeStatus.Reachable?Theme.Green:Color.DarkOrange;
        _notes.SetToolTip(_printer,DeviceAvailabilityText.Details(availability));
        bool plcRunning=serviceOnline&&plc?.CanCommand==true;
        bool applicatorError=serviceOnline&&(SameStatus(applicator,"Ошибка")||plc?.Communication is
            PlcCommunicationState.ProtocolError or PlcCommunicationState.ProbeError or PlcCommunicationState.HeartbeatLost or PlcCommunicationState.Stopped);
        _applicator.ForeColor=applicatorError?Color.DarkOrange:plcRunning?Theme.Green:Theme.Red;
        _notes.SetToolTip(_title,v?.Error??v?.Phase??"Нет связи со службой");_notes.SetToolTip(_phase,v?.Error??phase);
        _notes.SetToolTip(_applicator,applicator);
        bool busy=serviceOnline&&(automatic||v?.Busy==true);
        _print.Enabled=!busy&&!sending;
        _apply.Enabled=!busy&&markingEnabled&&manual&&plcRunning&&v?.ManualLabelReady==true;
        _automatic=serviceOnline&&automatic;
        _printActive=busy&&v?.Phase is "Подготовка" or "Печать" or "Ожидание этикетки" or "Повторная подготовка";
        _applyActive=busy&&v?.Phase is "Нанесение" or "Ход вперёд" or "Возврат";
        UpdateActivity();
    }
    private static bool SameStatus(string first,string second)=>string.Equals(first,second,StringComparison.OrdinalIgnoreCase);
    internal void SetBlinkPhase(bool dimmed) {
        _cpu.SetBlinkPhase(dimmed);
        _blink=!dimmed;UpdateActivity();
    }
    private void UpdateActivity() {
        _print.ShowActivity(_blink&&_printActive?_automatic?Theme.Green:Theme.Blue:null);
        _apply.ShowActivity(_blink&&_applyActive?_automatic?Theme.Green:Theme.Blue:null);
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        const int inset=12,gap=8,cpuWidth=CpuIndicators.PreferredWidth,buttonHeight=56;
        int width=ClientSize.Width;
        int phaseWidth=Math.Min(184,width/3);
        int phaseLeft=width-inset-phaseWidth;
        _title.SetBounds(inset,8,Math.Max(1,phaseLeft-inset-gap),24);
        _phase.SetBounds(phaseLeft,8,phaseWidth,24);
        int cpuLeft=width-inset-cpuWidth;
        int statusWidth=Math.Max(1,cpuLeft-inset-gap);
        _printer.SetBounds(inset,36,statusWidth,24);
        _applicator.SetBounds(inset,64,statusWidth,24);
        _cpu.SetBounds(cpuLeft,42,cpuWidth,CpuIndicators.PreferredHeight);
        int column=Math.Max(1,(width-4*gap)/3),top=ClientSize.Height-buttonHeight-gap;
        _print.SetBounds(gap,top,column,buttonHeight);
        _apply.SetBounds(2*gap+column,top,column,buttonHeight);
        _reset.SetBounds(3*gap+2*column,top,column,buttonHeight);
    }
    internal object LayoutDescription()=>new {name=Name,bounds=Bounds,buttons=new[]{_print,_apply,_reset}.Select(b=>new{b.Text,b.Bounds,b.Enabled}).ToArray()};
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        _cpu.CheckLayout();
        var buttons=new[]{_print,_apply,_reset};
        if(_title.Left!=12||_printer.Left!=12||_apply.Top<=_applicator.Bottom)
            throw new InvalidOperationException("Marker captions must have 12px insets and remain clear of the buttons.");
        if(buttons.Any(b=>b.Height!=56||b.Width!=buttons[0].Width||!b.Font.Equals(buttons[0].Font)||!ClientRectangle.Contains(b.Bounds))||
            !buttons.Select(b=>b.Text).SequenceEqual(new[]{"ПЕЧАТЬ","НАНЕСЕНИЕ","СБРОС"}))throw new InvalidOperationException("Marker control geometry differs.");
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}



