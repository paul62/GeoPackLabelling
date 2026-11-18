using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class LineSignalsPanel:Panel {
    private readonly Label _title=Theme.Label("ПЛК ЛИНИИ",16,true),_code=Theme.Label("Артикул ПЛК: —",14),_selected=Theme.Label("Артикул ПК: —",14);
    private readonly SignalLamp[] _signals=Enumerable.Range(0,8).Select(i=>new SignalLamp{Alarm=i==5,Font=Theme.Font(14)}).ToArray();
    private readonly SignalLamp _cpuError=new(){Text="ERROR",Alarm=true,Font=Theme.Font(14)};
    private readonly Label _cpu=Theme.Label("ЦПУ: неизвестно",14);
    internal const int ContentHeight=132;
    internal LineSignalsPanel() {
        BackColor=Theme.Widget;Controls.AddRange([_title,_code,_selected,_cpu,_cpuError,.._signals]);
    }
    internal void SetCpuBlinkPhase(bool dimmed)=>_cpuError.SetBlinkPhase(dimmed);
    internal void SetView(PlcView? plc,bool online,string selectedProduct) {
        bool known=online&&plc?.CanCommand==true;
        var now=DateTimeOffset.UtcNow;
        _cpu.Text=PlcCpuText.Display(plc,online,now);
        _cpu.ForeColor=ServiceEquipmentCard.CpuModeColor(PlcCpuText.CurrentMode(plc,online,now));
        _cpuError.Active=PlcCpuText.ErrorActive(plc,online);
        _title.Text=plc?.Role switch{PlcRole.RollLine=>"ПЛК НАМОТЧИКА",PlcRole.PalletLine=>"ПЛК ПАЛЛЕТАЙЗЕРА",PlcRole.PalletSide2Line=>"ПЛК ПАЛЛЕТАЙЗЕРА · 2",_=>"ПЛК ЛИНИИ"};
        _code.Text="Артикул ПЛК: "+(known&&!string.IsNullOrWhiteSpace(plc?.Exchange?.ProductCode)?plc.Exchange.ProductCode:"—");
        _selected.Text="Артикул ПК: "+(online&&!string.IsNullOrWhiteSpace(selectedProduct)?selectedProduct:"—");
        string[] names=["Запрос","Готов","Этикетка готова","Запрос нанесения","Печать завершена","Авария","Heartbeat ПЛК","Heartbeat ПК"];
        for(int i=0;i<_signals.Length;i++) {
            _signals[i].Text=names[i];
            _signals[i].Active=!known?null:i==6?true:i==7?plc?.Exchange?.PcHeartbeatHealthy:plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==names[i])?.Active;
        }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        int w=Math.Max(1,(Width-12)/2);
        const int cpuWidth=121,errorWidth=98;
        int cpuLeft=Math.Max(4,Width-cpuWidth-errorWidth-12);
        _title.SetBounds(4,0,Math.Max(1,cpuLeft-8),23);
        _cpu.SetBounds(cpuLeft,0,cpuWidth,23);
        _cpuError.SetBounds(Width-errorWidth-4,0,errorWidth,23);
        _code.SetBounds(4,24,w,20);
        _selected.SetBounds(8+w,24,w,20);
        int height=Math.Max(88,Height-44),rows=(_signals.Length+1)/2;
        for(int i=0;i<_signals.Length;i++) {
            int row=i/2,top=height*row/rows,bottom=height*(row+1)/rows;
            _signals[i].SetBounds(4+i%2*(w+4),44+top,w,bottom-top);
        }
    }
    internal void CheckUnknown(PlcView? plc) {
        SetView(plc,false,"test");
        if(_signals.Any(s=>s.Active is not null)||!_code.Text.EndsWith("—",StringComparison.Ordinal))throw new InvalidOperationException("Disconnected line retained active signals or a current product code.");
    }
}
