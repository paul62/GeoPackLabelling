using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class CpuIndicators : BorderPanel {
    internal const int PreferredWidth=170,RowHeight=18,Inset=3,PreferredHeight=RowHeight+2*Inset;
    private readonly SignalLamp _mode=new(){Text="RUN/STOP",Font=Theme.Font(14)};
    private readonly SignalLamp _error=new(){Text="ERROR",Alarm=true,Font=Theme.Font(14)};
    private readonly ToolTip _details=new();

    internal CpuIndicators() {
        Controls.AddRange([_mode,_error]);
    }
    internal void SetView(PlcView? plc,bool online,DateTimeOffset now) {
        bool available=online&&plc is {Communication:not (PlcCommunicationState.NoConnection or PlcCommunicationState.NotConfigured or PlcCommunicationState.ProtocolError or PlcCommunicationState.HeartbeatLost or PlcCommunicationState.ProbeError)};
        _mode.ShowCpuMode(PlcCpuText.CurrentMode(plc,available,now));
        _mode.ForeColor=_error.ForeColor=available?Theme.Ink:Theme.Muted;
        _details.SetToolTip(_mode,PlcCpuText.Display(plc,online,now)+"\n"+PlcCpuText.Diagnostics(plc,online));
        _error.Active=PlcCpuText.ErrorActive(plc,available);
    }
    internal void SetBlinkPhase(bool dimmed)=>_error.SetBlinkPhase(dimmed);
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);
        if(_mode is null)return;
        const int sideInset=5;
        int width=Math.Max(1,ClientSize.Width-2*sideInset);
        int modeWidth=width*55/100;
        _mode.SetBounds(sideInset,Inset,modeWidth,RowHeight);
        _error.SetBounds(_mode.Right,Inset,width-modeWidth,RowHeight);
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        if(_mode.Right!=_error.Left||_mode.Top!=_error.Top||
            _error.Bottom>ClientSize.Height-Inset||Region is null||Region.IsVisible(0,0))
            throw new InvalidOperationException("CPU indicators must share one row inside a rounded panel.");
    }
    protected override void Dispose(bool disposing) {
        if(disposing)_details.Dispose();
        base.Dispose(disposing);
    }
}
