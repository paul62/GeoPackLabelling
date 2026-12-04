using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class LineStatusCard : RoundedCard {
    private readonly ResponsiveLayout _responsiveLayout = new();
    internal const int CardWidth=256,CardHeight=90;
    private readonly ToolTip _details=new();

    public LineStatusCard() => InitializeComponent();

    [System.ComponentModel.DefaultValue("ПЛК ЛИНИИ")]
    public string Caption { get => _title.Text; set => _title.Text = value; }

    internal void EnableRuntimeLayout()
    {
        _cpu.EnableRuntimeLayout();
        _responsiveLayout.Start(
            (_title, new Rectangle(8, 2, 240, 16)),
            (_connection, new Rectangle(8, 19, 110, 18)),
            (_ekn, new Rectangle(124, 19, 124, 18)),
            (_cpu, new Rectangle(8, 37, 240, 24)),
            (_prepare, new Rectangle(8, 63, 117, 18)),
            (_apply, new Rectangle(131, 63, 117, 18)));
        PerformLayout();
    }

    internal void SetView(PlcView? plc,bool online,DateTimeOffset now,PlcView? secondArea=null) {
        var state=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _connection.Text=DeviceAvailabilityText.Plc(state);
        _connection.ForeColor=state switch {
            PlcCommunicationState.Running=>Theme.Green,
            PlcCommunicationState.NoConnection or PlcCommunicationState.NotConfigured=>Theme.Red,
            _=>Color.DarkOrange
        };
        _details.SetToolTip(_connection,(online?plc?.Error:"Нет связи со службой")+"\n"+DeviceAvailabilityText.Details(plc?.Availability));
        _cpu.SetView(plc,online,now);

        var exchange=online&&plc?.CanCommand==true?plc.Exchange:null;
        var second=online&&secondArea?.CanCommand==true?secondArea.Exchange:null;
        string? firstEkn=ReadEkn(exchange),secondEkn=ReadEkn(second);
        bool different=firstEkn is not null&&secondEkn is not null&&firstEkn!=secondEkn;
        _ekn.Text=different?firstEkn+" / "+secondEkn:"EKN: "+(firstEkn??secondEkn??"—");
        _details.SetToolTip(_ekn,different?$"EKN 1: {firstEkn}\nEKN 2: {secondEkn}":_ekn.Text);
        _prepare.Active=RequestState("Запрос");
        _apply.Active=RequestState("Запрос нанесения");

        bool? RequestState(string name) {
            bool? first=exchange?.Signals.FirstOrDefault(s=>s.Name==name)?.Active;
            if(secondArea is null)return first;
            bool? other=second?.Signals.FirstOrDefault(s=>s.Name==name)?.Active;
            return first==true||other==true?true:first==false&&other==false?false:null;
        }
    }

    private static string? ReadEkn(PlcExchangeView? exchange) =>
        string.IsNullOrWhiteSpace(exchange?.ProductCode)?null:exchange.ProductCode.TrimEnd();

    internal void SetCpuBlinkPhase(bool dimmed)=>_cpu.SetBlinkPhase(dimmed);

    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_responsiveLayout.IsReady) return;
        const int inset=8,gap=6;
        int width=Math.Max(1,ClientSize.Width-2*inset),half=width/2;
        int connectionWidth=Math.Min(110,half),eknLeft=inset+connectionWidth+gap;
        _responsiveLayout.SetBounds(_title, inset,2,width,16);
        _responsiveLayout.SetBounds(_connection, inset,19,connectionWidth,18);
        _responsiveLayout.SetBounds(_ekn, eknLeft,19,width-connectionWidth-gap,18);
        _responsiveLayout.SetBounds(_cpu, inset,37,width,CpuIndicators.PreferredHeight);
        int requestWidth=(width-gap)/2;
        _responsiveLayout.SetBounds(_prepare, inset,_cpu.Bottom+2,requestWidth,CpuIndicators.RowHeight);
        _responsiveLayout.SetBounds(_apply, _prepare.Right+gap,_prepare.Top,width-requestWidth-gap,CpuIndicators.RowHeight);
    }

    internal void CheckLayout() {
        LayoutAudit.Check(this);
        _cpu.CheckLayout();
    }

    internal static void CheckRequestDisplay() {
        using var card = new LineStatusCard { Name = "TestLine", Caption = "ПЛК ПАЛЛЕТАЙЗЕРА" };
        card.EnableRuntimeLayout();
        var now=DateTimeOffset.UtcNow;
        var plc=new PlcView("line",PlcRole.PalletLine,true,now,null,PlcExecutionState.Running,
            Exchange:new(null,null,null,null,[new("Запрос",true),new("Запрос нанесения",false)],ProductCode:"123456  "));
        card.SetView(plc,true,now);
        if(card._prepare.Active!=true||card._apply.Active!=false||card._ekn.Text!="EKN: 123456")
            throw new InvalidOperationException("Line status did not display its EKN and request bits.");
        var second=plc with {Role=PlcRole.PalletSide2Line,
            Exchange=new(null,null,null,null,[new("Запрос",false),new("Запрос нанесения",true)],ProductCode:"234567")};
        card.SetView(plc,true,now,second);
        if(card._prepare.Active!=true||card._apply.Active!=true||card._ekn.Text!="123456 / 234567")
            throw new InvalidOperationException("The second pallet area did not contribute to the line status.");
        card.SetView(plc,false,now,second);
        if(card._prepare.Active is not null||card._apply.Active is not null||card._ekn.Text!="EKN: —")
            throw new InvalidOperationException("Disconnected line retained stale requests or EKN.");
    }

    protected override void Dispose(bool disposing){if(disposing)_details.Dispose();base.Dispose(disposing);}
}
