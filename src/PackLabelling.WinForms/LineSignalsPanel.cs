using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class LineSignalsPanel:Panel {
    private readonly Label _title=Theme.Label("ПЛК ЛИНИИ",18,true),_code=Theme.Label("Код продукта ПЛК: —",17),_selected=Theme.Label("Артикул приложения: —",16);
    private readonly SignalLamp[] _signals=Enumerable.Range(0,8).Select(i=>new SignalLamp{Alarm=i==5}).ToArray();
    private readonly Label _cpu=Theme.Label("ЦПУ: неизвестно",16);
    internal const int ContentHeight=208;
    internal LineSignalsPanel() {
        BackColor=Theme.Widget;Controls.AddRange([_title,_code,_selected,_cpu,.._signals]);
    }
    internal void SetView(PlcView? plc,bool online,string selectedProduct) {
        bool known=online&&plc?.CanCommand==true;
        _cpu.Text=PlcCpuText.Display(plc,online,DateTimeOffset.UtcNow);
        _title.Text=plc?.Role switch{PlcRole.RollLine=>"ПЛК НАМОТЧИКА",PlcRole.PalletLine=>"ПЛК ПАЛЛЕТАЙЗЕРА",PlcRole.PalletSide2Line=>"ПЛК ПАЛЛЕТАЙЗЕРА · СТОРОНА 2",_=>"ПЛК ЛИНИИ"};
        _code.Text="Код продукта ПЛК: "+(known&&!string.IsNullOrWhiteSpace(plc?.Exchange?.ProductCode)?plc.Exchange.ProductCode:"—");
        _selected.Text="Артикул приложения: "+(online&&!string.IsNullOrWhiteSpace(selectedProduct)?selectedProduct:"—");
        string[] names=["Запрос","Готов","Этикетка готова","Запрос нанесения","Печать завершена","Авария","Heartbeat ПЛК","Heartbeat ПК"];
        for(int i=0;i<_signals.Length;i++) {
            _signals[i].Text=names[i];
            _signals[i].Active=!known?null:i==6?true:i==7?plc?.Exchange?.PcHeartbeatHealthy:plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==names[i])?.Active;
        }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        _title.SetBounds(4,0,Width-172,28);_cpu.SetBounds(Width-164,0,160,28);_code.SetBounds(4,30,Width-8,26);_selected.SetBounds(4,58,Width-8,24);
        int w=Math.Max(1,(Width-12)/2);
        for(int i=0;i<_signals.Length;i++)_signals[i].SetBounds(4+i%2*(w+4),88+i/2*28,w,26);
    }
    internal void CheckUnknown(PlcView? plc) {
        SetView(plc,false,"test");
        if(_signals.Any(s=>s.Active is not null)||!_code.Text.EndsWith("—",StringComparison.Ordinal))throw new InvalidOperationException("Disconnected line retained active signals or a current product code.");
    }
}
