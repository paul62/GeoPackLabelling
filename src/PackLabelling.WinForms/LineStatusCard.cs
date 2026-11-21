using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class LineStatusCard : BorderPanel {
    internal const int CardWidth=256,CardHeight=72;
    private static readonly Font RequestFont=Theme.Font(14);
    private readonly Label _title;
    private readonly Label _connection=Theme.Label("НЕТ СВЯЗИ",14,true);
    private readonly Label _ekn=Theme.Label("EKN: —",14);
    private readonly CpuIndicators _cpu=new();
    private readonly SignalLamp _prepare=new(){Text="Подготовка",AccessibleName="Запрос подготовки",Font=RequestFont};
    private readonly SignalLamp _apply=new(){Text="Наклеивание",AccessibleName="Запрос наклеивания",Font=RequestFont};
    private readonly ToolTip _details=new();

    internal LineStatusCard(string name,string title) {
        Name=name;BackColor=Theme.Widget;
        _title=Theme.Label(title,13,true);
        _ekn.TextAlign=ContentAlignment.MiddleRight;
        Controls.AddRange([_title,_connection,_ekn,_cpu,_prepare,_apply]);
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
        base.OnLayout(e);if(_title is null)return;
        const int inset=8,gap=6;
        int width=Math.Max(1,ClientSize.Width-2*inset),half=width/2,right=inset+half;
        int connectionWidth=Math.Min(110,half),eknLeft=inset+connectionWidth+gap;
        _title.SetBounds(inset,2,width,16);
        _connection.SetBounds(inset,19,connectionWidth,18);
        _ekn.SetBounds(eknLeft,19,width-connectionWidth-gap,18);
        _cpu.SetBounds(inset,37,width,16);
        _prepare.SetBounds(inset,53,half-gap,18);
        _apply.SetBounds(right,53,width-half,18);
    }

    internal void CheckLayout() {
        LayoutAudit.Check(this);
        LayoutAudit.Check(_cpu);
        var columns=_cpu.Controls.OfType<SignalLamp>().Select(lamp=>_cpu.Left+lamp.Left);
        if(!columns.SequenceEqual(new[]{_prepare.Left,_apply.Left}))
            throw new InvalidOperationException("CPU and request indicators do not share the same columns.");
    }

    internal static void CheckRequestDisplay() {
        using var card=new LineStatusCard("TestLine","ПЛК ПАЛЛЕТАЙЗЕРА"){Size=new(CardWidth,CardHeight)};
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
