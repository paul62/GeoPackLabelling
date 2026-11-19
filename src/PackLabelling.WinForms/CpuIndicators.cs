using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class CpuIndicators : Panel {
    internal const int PreferredWidth=184;
    private readonly SignalLamp _mode=new(){Text="RUN/STOP",Font=Theme.Font(14)};
    private readonly SignalLamp _error=new(){Text="ERROR",Alarm=true,Font=Theme.Font(14)};
    private readonly ToolTip _details=new();

    internal CpuIndicators() {
        BackColor=Color.Transparent;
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
        int modeWidth=Width*3/5;
        _mode.SetBounds(0,0,modeWidth,Height);
        _error.SetBounds(modeWidth,0,Width-modeWidth,Height);
    }
    protected override void Dispose(bool disposing) {
        if(disposing)_details.Dispose();
        base.Dispose(disposing);
    }
}
