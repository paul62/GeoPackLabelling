using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class LineSignalsPanel : BorderPanel {
    private static readonly string[] SignalNames=["Запрос","Готов","Этикетка готова","Запрос нанесения",
        "Печать завершена","Авария","Heartbeat ПЛК","Heartbeat ПК"];
    private readonly Label _title,_connection=Theme.Label("НЕТ СВЯЗИ",14,true),_selected=Theme.Label("Артикул ПК: —",14);
    private readonly Label[] _codes=[Theme.Label("",14),Theme.Label("",14)];
    private readonly SignalLamp[][] _signals=[CreateSignals(),CreateSignals()];
    private readonly CpuIndicators _cpu=new();
    private readonly ToolTip _notes=new();
    private readonly bool _pallet;
    private bool _hasSecond;
    internal const int ContentHeight=146;

    internal LineSignalsPanel(bool pallet) {
        _pallet=pallet;
        Name=pallet?"PalletizerServiceZone":"WinderServiceZone";
        _title=Theme.Label(pallet?"ПЛК ПАЛЛЕТАЙЗЕРА":"ПЛК НАМОТЧИКА",17,true);
        Controls.AddRange([_title,_connection,_selected,_cpu,.._codes,.._signals[0],.._signals[1]]);
        SetArea(1,null,false,false);
    }
    private static SignalLamp[] CreateSignals()=>SignalNames.Select((name,i)=>
        new SignalLamp{Text=name,Alarm=i==5,Font=Theme.Font(14)}).ToArray();

    internal void SetCpuBlinkPhase(bool dimmed)=>_cpu.SetBlinkPhase(dimmed);
    internal void SetView(PlcView? plc,PlcView? second,bool online,string selectedProduct,DateTimeOffset now) {
        bool twoAreas=_pallet&&second is not null;
        _cpu.SetView(plc,online,now);
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _connection.Text=DeviceAvailabilityText.Plc(status).ToUpperInvariant();
        _connection.ForeColor=status==PlcCommunicationState.Running?Theme.Green:status==PlcCommunicationState.NoConnection?Theme.Red:Color.DarkOrange;
        _notes.SetToolTip(_connection,plc?.Error);
        _selected.Text="Артикул ПК: "+(online&&!string.IsNullOrWhiteSpace(selectedProduct)?selectedProduct:"—");
        _hasSecond=twoAreas;
        SetArea(0,plc,online,true);
        SetArea(1,second,online,twoAreas);
        PerformLayout();
    }
    private void SetArea(int area,PlcView? plc,bool online,bool visible) {
        bool known=online&&plc?.CanCommand==true;
        var prefix=_hasSecond?$"Сторона {area+1} · ":"";
        _codes[area].Text=prefix+"Артикул ПЛК: "+(known&&!string.IsNullOrWhiteSpace(plc?.Exchange?.ProductCode)?plc.Exchange.ProductCode:"—");
        _codes[area].Visible=visible;
        _notes.SetToolTip(_codes[area],plc?.Error);
        for(int i=0;i<SignalNames.Length;i++) {
            var lamp=_signals[area][i];lamp.Visible=visible;
            lamp.Active=!known?null:i==6?true:i==7?plc?.Exchange?.PcHeartbeatHealthy:
                plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==SignalNames[i])?.Active;
        }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        const int inset=10,gap=8;
        int width=Math.Max(1,ClientSize.Width-2*inset);
        int cpuWidth=CpuIndicators.PreferredWidth;
        _title.SetBounds(inset,5,Math.Max(1,width-cpuWidth-gap),22);
        _cpu.SetBounds(inset+width-cpuWidth,5,cpuWidth,22);
        int half=(width-gap)/2;
        _connection.SetBounds(inset,27,half,19);
        _selected.SetBounds(inset+half+gap,27,width-half-gap,19);
        int areaWidth=_hasSecond?half:width;
        for(int area=0;area<(_hasSecond?2:1);area++) {
            int left=inset+area*(areaWidth+gap);
            _codes[area].SetBounds(left,48,areaWidth,19);
            int cell=(areaWidth-gap)/2;
            for(int i=0;i<SignalNames.Length;i++)
                _signals[area][i].SetBounds(left+i%2*(cell+gap),68+i/2*18,cell,18);
        }
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        LayoutAudit.Check(_cpu);
    }
    internal void CheckUnknown(PlcView? plc,PlcView? second) {
        SetView(plc,second,false,"test",DateTimeOffset.UtcNow);
        if(_signals.SelectMany(s=>s).Any(s=>s.Active is not null)||_codes.Any(c=>!c.Text.EndsWith("—",StringComparison.Ordinal)))
            throw new InvalidOperationException("Disconnected line retained active signals or a current product code.");
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}
