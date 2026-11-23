using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class CpuIndicators : BorderPanel {
    internal const int PreferredWidth=106,RowHeight=18,Inset=3,PreferredHeight=2*RowHeight+2*Inset;
    private readonly SignalLamp _mode=new(){Text="RUN/STOP",Font=Theme.Font(14)};
    private readonly SignalLamp _error=new(){Text="ERROR",Alarm=true,Font=Theme.Font(14)};
    private readonly ToolTip _details=new();

    internal CpuIndicators() {
        Controls.AddRange([_mode,_error]);
    }
    internal void SetView(PlcView? plc,bool online,DateTimeOffset now) {
        _mode.ShowCpuMode(PlcCpuText.CurrentMode(plc,online,now));
        _details.SetToolTip(_mode,PlcCpuText.Display(plc,online,now)+"\n"+PlcCpuText.Diagnostics(plc,online));
        _error.Active=PlcCpuText.ErrorActive(plc,online);
    }
    internal void SetBlinkPhase(bool dimmed)=>_error.SetBlinkPhase(dimmed);
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);
        if(_mode is null)return;
        const int sideInset=5;
        int width=Math.Max(1,ClientSize.Width-2*sideInset);
        _mode.SetBounds(sideInset,Inset,width,RowHeight);
        _error.SetBounds(sideInset,_mode.Bottom,width,RowHeight);
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        if(_mode.Left!=_error.Left||_mode.Bottom!=_error.Top||
            _error.Bottom>ClientSize.Height-Inset||Region is null||Region.IsVisible(0,0))
            throw new InvalidOperationException("CPU indicators must be stacked inside a rounded panel.");
    }
    protected override void Dispose(bool disposing) {
        if(disposing)_details.Dispose();
        base.Dispose(disposing);
    }
}
