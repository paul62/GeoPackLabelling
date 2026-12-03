using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class LineSignalsPanel : RoundedCard {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private static readonly string[] SignalNames=["Запрос","Готов","Этикетка готова","Запрос нанесения",
        "Авария"];
    private readonly ToolTip _notes=new();
    private bool _pallet;
    private bool _hasSecond;
    internal const int ContentHeight=128;

    private readonly Label[] _codes;
    private readonly SignalLamp[][] _signals;

    public LineSignalsPanel()
    {
        InitializeComponent();
        _codes = [_code0, _code1];
        _signals = [[_signal00, _signal01, _signal02, _signal03, _signal04],
                    [_signal10, _signal11, _signal12, _signal13, _signal14]];
    }

    [System.ComponentModel.DefaultValue("ПЛК ЛИНИИ")]
    public string Caption { get => _title.Text; set => _title.Text = value; }

    internal void EnableRuntimeLayout(bool pallet)
    {
        _pallet = pallet;
        _cpu.EnableRuntimeLayout();
        _responsiveLayout.Start(
            (_title, new Rectangle(10, 5, 542, 22)),
            (_cpu, new Rectangle(560, 5, 170, 24)),
            (_connection, new Rectangle(10, 27, 356, 19)),
            (_selected, new Rectangle(374, 27, 178, 19)),
            (_code0, new Rectangle(10, 48, 720, 19)),
            (_signal00, new Rectangle(10, 68, 356, 18)),
            (_signal01, new Rectangle(374, 68, 356, 18)),
            (_signal02, new Rectangle(10, 86, 356, 18)),
            (_signal03, new Rectangle(374, 86, 356, 18)),
            (_signal04, new Rectangle(10, 104, 356, 18)),
            (_code1, new Rectangle(374, 48, 356, 19)),
            (_signal10, new Rectangle(374, 68, 174, 18)),
            (_signal11, new Rectangle(556, 68, 174, 18)),
            (_signal12, new Rectangle(374, 86, 174, 18)),
            (_signal13, new Rectangle(556, 86, 174, 18)),
            (_signal14, new Rectangle(374, 104, 174, 18)));
        PerformLayout();
        SetArea(1, null, false, false);
    }

    internal void SetCpuBlinkPhase(bool dimmed)=>_cpu.SetBlinkPhase(dimmed);
    internal void SetView(PlcView? plc,PlcView? second,bool online,string selectedProduct,DateTimeOffset now) {
        bool twoAreas=_pallet&&second is not null;
        _cpu.SetView(plc,online,now);
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _connection.Text=status==PlcCommunicationState.Running?"НА СВЯЗИ":"НЕТ СВЯЗИ";
        _connection.ForeColor=status==PlcCommunicationState.Running?Theme.Green:Theme.Red;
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
            lamp.Active=!known?null:plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==SignalNames[i])?.Active;
        }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_responsiveLayout.IsReady) return;
        const int inset=10,gap=8;
        int width=Math.Max(1,ClientSize.Width-2*inset);
        int cpuLeft=inset+width-CpuIndicators.PreferredWidth;
        _responsiveLayout.SetBounds(_title, inset,5,Math.Max(1,cpuLeft-inset-gap),22);
        _responsiveLayout.SetBounds(_cpu, cpuLeft,5,CpuIndicators.PreferredWidth,CpuIndicators.PreferredHeight);
        int half=(width-gap)/2;
        _responsiveLayout.SetBounds(_connection, inset,27,half,19);
        int selectedLeft=inset+half+gap;
        _responsiveLayout.SetBounds(_selected, selectedLeft,27,Math.Max(1,cpuLeft-selectedLeft-gap),19);
        int areaWidth=_hasSecond?half:width;
        for(int area=0;area<(_hasSecond?2:1);area++) {
            int left=inset+area*(areaWidth+gap);
            _responsiveLayout.SetBounds(_codes[area], left,48,areaWidth,19);
            int cell=(areaWidth-gap)/2;
            for(int i=0;i<SignalNames.Length;i++)
                _responsiveLayout.SetBounds(_signals[area][i], left+i%2*(cell+gap),68+i/2*18,cell,18);
        }
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        _cpu.CheckLayout();
    }
    internal void CheckUnknown(PlcView? plc,PlcView? second) {
        SetView(plc,second,false,"test",DateTimeOffset.UtcNow);
        if(_signals.SelectMany(s=>s).Any(s=>s.Active is not null)||_codes.Any(c=>!c.Text.EndsWith("—",StringComparison.Ordinal)))
            throw new InvalidOperationException("Disconnected line retained active signals or a current product code.");
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}
