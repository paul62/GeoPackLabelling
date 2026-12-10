using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed partial class MarkerControl : RoundedCard {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private MarkerId _id;
    private readonly ToolTip _notes=new();
    private bool _printActive,_applyActive,_automatic,_blink;
    public Func<MarkerId,CommandKind,Task>? Command;
    public MarkerControl() => InitializeComponent();

    [System.ComponentModel.DefaultValue("МАРКИРАТОР РУЛОНА")]
    public string Caption { get => _title.Text; set => _title.Text = value; }

    internal void Connect(MarkerId id)
    {
        _id = id;
        _responsiveLayout.Start(
            (_title, new Rectangle(12, 8, 596, 24)),
            (_printer, new Rectangle(12, 36, 596, 24)),
            (_applicator, new Rectangle(12, 64, 596, 24)),
            (_print, new Rectangle(8, 100, 196, 56)),
            (_apply, new Rectangle(212, 100, 196, 56)),
            (_reset, new Rectangle(416, 100, 196, 56)));
        PerformLayout();
        _print.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Print);};
        _apply.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.PrintAndApply);};
        _reset.Click+=async(_,_)=>{if(Command is not null)await Command(_id,CommandKind.Reset);};
    }
    public void SetView(MarkerView? v,bool manual,bool serviceOnline,PlcView? plc,bool markingEnabled,bool automatic,bool sending,bool readOnly=false) {
        var availability=serviceOnline?v?.Availability:null;
        string printer=!serviceOnline?"Нет связи":availability is null?v?.Printer??"Нет связи":
            availability.Method=="Очередь Windows"?
                availability.Status switch {
                    DeviceProbeStatus.Reachable=>"Ожидание",
                    DeviceProbeStatus.Unreachable=>"Не в сети",
                    _=>"Очередь не проверена"
                }:
                DeviceAvailabilityText.Status(availability.Status);
        string applicator=serviceOnline?v?.Applicator??"Нет связи":"Нет связи";
        string phase=v?.Phase??"Ожидание";
        if(!serviceOnline)printer=applicator="Нет связи со службой";
        else {
            if(availability?.Status!=DeviceProbeStatus.Unreachable&&v?.Busy==true&&
                phase is ("Подготовка" or "Печать" or "Ожидание этикетки" or "Повторная подготовка"))printer="Печать";
            if(plc?.CanCommand==true)applicator=phase switch {
                "Ожидание запроса"=>"Этикетка готова",
                "Ход вперёд" or "Возврат" or "Нанесение"=>"Нанесение",
                "Сброс"=>"Сброс",
                _ when v?.Error is not null=>"Ошибка",
                _ when !markingEnabled=>"Отключено",
                _=>"Ожидание"
            };
        }
        _printer.Text="● ПРИНТЕР: "+printer.ToUpperInvariant();
        _applicator.Text="● АППЛИКАТОР: "+applicator.ToUpperInvariant();
        _printer.ForeColor=!serviceOnline?Theme.Muted:availability?.Status switch {
            DeviceProbeStatus.Unreachable=>Theme.Red,
            DeviceProbeStatus.ProbeError when availability.Method!="Очередь Windows"=>Theme.Red,
            DeviceProbeStatus.Reachable=>Theme.Green,
            _=>Color.DarkOrange
        };
        _notes.SetToolTip(_printer,DeviceAvailabilityText.Details(availability));
        bool plcRunning=serviceOnline&&plc?.CanCommand==true;
        bool applicatorError=serviceOnline&&(SameStatus(applicator,"Ошибка")||plc?.Communication is
            PlcCommunicationState.ProtocolError or PlcCommunicationState.ProbeError or PlcCommunicationState.HeartbeatLost or PlcCommunicationState.Stopped);
        _applicator.ForeColor=applicatorError?Color.DarkOrange:plcRunning?Theme.Green:Theme.Red;
        _notes.SetToolTip(_title,v?.Error??v?.Phase??"Нет связи со службой");
        _notes.SetToolTip(_applicator,v?.Error??applicator);
        bool busy=serviceOnline&&(automatic||v?.Busy==true);
        _print.Enabled=!readOnly&&!busy&&!sending;
        _apply.Enabled=!readOnly&&!busy&&markingEnabled&&manual&&plcRunning&&v?.CanApply!=true&&(v?.ManualCycleReady??(v?.Error is null));
        _reset.Enabled=!readOnly;
        _automatic=serviceOnline&&automatic;
        _printActive=busy&&v?.Phase is "Подготовка" or "Печать" or "Ожидание этикетки" or "Повторная подготовка";
        _applyActive=busy&&v?.Phase is "Нанесение" or "Ход вперёд" or "Возврат";
        UpdateActivity();
    }
    private static bool SameStatus(string first,string second)=>string.Equals(first,second,StringComparison.OrdinalIgnoreCase);
    internal void SetBlinkPhase(bool dimmed) {
        _blink=!dimmed;UpdateActivity();
    }
    private void UpdateActivity() {
        _print.ShowActivity(_blink&&_printActive?_automatic?Theme.Green:Theme.Blue:null);
        _apply.ShowActivity(_blink&&_applyActive?_automatic?Theme.Green:Theme.Blue:null);
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_responsiveLayout.IsReady) return;
        const int inset=12,gap=8,buttonHeight=56;
        int width=ClientSize.Width;
        int statusWidth=Math.Max(1,width-2*inset);
        _responsiveLayout.SetBounds(_title, inset,8,statusWidth,24);
        _responsiveLayout.SetBounds(_printer, inset,36,statusWidth,24);
        _responsiveLayout.SetBounds(_applicator, inset,64,statusWidth,24);
        int column=Math.Max(1,(width-4*gap)/3),top=ClientSize.Height-buttonHeight-gap;
        _responsiveLayout.SetBounds(_print, gap,top,column,buttonHeight);
        _responsiveLayout.SetBounds(_apply, 2*gap+column,top,column,buttonHeight);
        _responsiveLayout.SetBounds(_reset, 3*gap+2*column,top,column,buttonHeight);
    }
    internal object LayoutDescription()=>new {name=Name,bounds=Bounds,buttons=new[]{_print,_apply,_reset}.Select(b=>new{b.Text,b.Bounds,b.Enabled}).ToArray()};
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        foreach(var label in new[]{_title,_printer,_applicator})
            if(label.Text.Length>0&&TextRenderer.MeasureText(label.Text,label.Font).Width>label.Width)
                throw new InvalidOperationException("Marker status extends outside its card.");
        var buttons=new[]{_print,_apply,_reset};
        if(_title.Left!=12||_printer.Left!=12||_apply.Top<=_applicator.Bottom)
            throw new InvalidOperationException("Marker captions must have 12px insets and remain clear of the buttons.");
        if(buttons.Any(b=>b.Height!=56||b.Width!=buttons[0].Width||!b.Font.Equals(buttons[0].Font)||!ClientRectangle.Contains(b.Bounds))||
            !buttons.Select(b=>b.Text).SequenceEqual(new[]{"ПЕЧАТЬ","ПЕЧАТЬ И\nНАНЕСЕНИЕ","СБРОС"}))throw new InvalidOperationException("Marker control geometry differs.");
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}



