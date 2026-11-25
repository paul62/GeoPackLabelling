using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ServiceEquipmentCard : BorderPanel {
    private static readonly Font SignalFont=Theme.Font(14);
    private readonly Label _title,_status=Theme.Label("НЕТ СВЯЗИ",14,true),
        _inputsTitle=Theme.Label("ВХОДЫ",15,true),_outputsTitle=Theme.Label("ВЫХОДЫ",15,true),_empty=Theme.Label("Сигналы пока не считаны",15);
    private readonly List<SignalLamp> _inputs=[];
    private readonly CpuIndicators _cpu=new();
    private readonly CheckBox _manual=new(){Text="Включить управление",Font=Theme.ActionFont,AutoEllipsis=true,Enabled=false};
    private readonly Button _reset=Theme.Button("СБРОС АВАРИЙ");
    private readonly SignalLamp _mode=new(){Text="СЕРВИС",Font=SignalFont};
    private readonly Label _alarm=Theme.Label("Нет данных об авариях",15);
    private readonly SignalLamp[] _exchange=Enumerable.Range(0,6).Select(i=>new SignalLamp{Alarm=i==4,Font=SignalFont}).ToArray();
    private readonly List<(SignalLamp State,Button Command)> _outputs=[];
    private string[] _inputNames=[],_outputNames=[];
    private PlcServiceIoView? _view;
    private bool _canWrite;
    internal const int ContentHeight=338;
    private readonly ToolTip _notes=new();
    public Func<string,string,bool,Task>? OutputRequested;
    public Func<Task>? ResetRequested;
    public ServiceEquipmentCard(string title) {
        _title=Theme.Label(title,16,true);_status.ForeColor=Theme.Red;Name="Service"+title.Replace(" ","");
        _reset.Enabled=false;
        Controls.AddRange([_title,_status,_cpu,.._exchange,_alarm,_mode,_manual,_reset,_inputsTitle,_outputsTitle,_empty]);
        Rebuild(["Дома","Этикетка","Подушка","Нижнее положение"],["Поддув","Вакуум","Вперёд","Назад"]);
        _manual.CheckedChanged+=(_,_)=>UpdateCommands();
        _reset.Click+=async(_,_)=>{if(ResetRequested is {} reset)await reset();};
        _empty.Visible=false;
    }
    internal void SetCpuBlinkPhase(bool dimmed)=>_cpu.SetBlinkPhase(dimmed);
    internal void SetAlarm(ApplicatorAlarmView? alarm,bool online) {
        bool known=online&&alarm?.Known==true;
        ushort? code=known?alarm!.Code:null;
        _alarm.Text=!known?"Нет данных об авариях":code is null?"Аварий нет":$"Авария {code} · {alarm!.Message}";
        _alarm.ForeColor=!known?Theme.Muted:code is null?Theme.Green:Theme.Red;
        _notes.SetToolTip(_alarm,_alarm.Text);
    }
    public void SetView(PlcView? plc,PlcServiceIoView? io,bool online,bool canWrite,bool markingDisabled=false,bool canReset=false) {
        string[] inputNames=(io?.Inputs??[]).Select(x=>x.Name).ToArray(),outputNames=(io?.Outputs??[]).Select(x=>x.Name).ToArray();
        bool retainNames=(!online||plc?.CanCommand!=true)&&inputNames.Length==0&&outputNames.Length==0;
        if(!retainNames&&(!_inputNames.SequenceEqual(inputNames)||!_outputNames.SequenceEqual(outputNames)))Rebuild(inputNames,outputNames);
        _view=io;_canWrite=canWrite;
        _reset.Enabled=online&&plc?.CanCommand==true&&canReset;
        _manual.Enabled=online&&markingDisabled;
        if(!_manual.Enabled||plc?.CanCommand!=true)_manual.Checked=false;
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _status.Text=status==PlcCommunicationState.Running?"НА СВЯЗИ":"НЕТ СВЯЗИ";
        _status.ForeColor=status==PlcCommunicationState.Running?Theme.Green:Theme.Red;
        var now=DateTimeOffset.UtcNow;
        _cpu.SetView(plc,online,now);
        _notes.SetToolTip(_status,(online?plc?.Error:"Нет связи со службой")+"\n"+DeviceAvailabilityText.Details(plc?.Availability));
        bool known=online&&plc?.CanCommand==true&&io is not null;
        string[] names=["Запрос","Готов","Этикетка готова","Запрос нанесения","Авария","ПК → маркировка"];
        for(int i=0;i<_exchange.Length;i++) {
            bool? active=!known?null:i==5?plc?.Exchange?.MarkingEnabled:plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==names[i])?.Active;
            _exchange[i].Text=names[i];_exchange[i].Active=active;
        }
        _mode.Active=known?io!.ServiceModeActive:null;
        for(int i=0;i<_inputs.Count;i++) {
            var signal=io?.Inputs.FirstOrDefault(s=>s.Name==_inputNames[i]);_inputs[i].Active=known?signal?.Active:null;
        }
        for(int i=0;i<_outputs.Count;i++) {
            var signal=io?.Outputs.FirstOrDefault(s=>s.Name==_outputNames[i]);var row=_outputs[i];
            row.State.Active=known?signal?.Active:null;
            row.Command.Text=(signal?.Requested??signal?.Active)==true?"ВЫКЛЮЧИТЬ":"ВКЛЮЧИТЬ";row.Command.Enabled=known&&canWrite&&_manual.Checked&&signal is not null;
        }
        _empty.Visible=_inputs.Count==0&&_outputs.Count==0;
    }
    private void UpdateCommands() {
        for(int i=0;i<_outputs.Count;i++)
            _outputs[i].Command.Enabled=_canWrite&&_manual.Checked&&_view?.Outputs.Any(s=>s.Name==_outputNames[i])==true;
    }
    private void Rebuild(string[] inputs,string[] outputs) {
        SuspendLayout();
        try {
            foreach(var input in _inputs)input.Dispose();
            foreach(var output in _outputs){output.State.Dispose();output.Command.Dispose();}
            _inputs.Clear();_outputs.Clear();_inputNames=inputs;_outputNames=outputs;
            foreach(string name in inputs){var label=new SignalLamp{Text=name,Font=SignalFont};_inputs.Add(label);Controls.Add(label);}
            foreach(string name in outputs) {
                var state=new SignalLamp{Text=name,Font=SignalFont,AccessibleName=name};
                var command=Theme.Button("ВКЛЮЧИТЬ");command.AccessibleName=name;command.Enabled=false;
                string captured=name;
                command.Click+=async(_,_)=> {
                    var view=_view;var signal=view?.Outputs.FirstOrDefault(x=>x.Name==captured);
                    if(!_canWrite||!_manual.Checked||view is null||signal is null||OutputRequested is null)return;
                    await OutputRequested(view.PlcId,captured,!(signal.Requested??signal.Active));
                };
                _outputs.Add((state,command));Controls.AddRange([state,command]);
            }
        } finally{ResumeLayout(true);}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);
        if (_title is null) return;
        const int inset=10,gap=8,lampHeight=19,buttonHeight=44,outputRow=68;
        int full=Math.Max(1,ClientSize.Width-2*inset),half=(full-gap)/2,right=half+gap;
        int y=5;
        void Place(Control control,int x,int row,int width,int height) =>
            control.SetBounds(inset+x,row,Math.Max(1,width),height);
        int cpuWidth=CpuIndicators.PreferredWidth;
        Place(_title,0,y,full-cpuWidth-gap,23);
        Place(_cpu,full-cpuWidth,y,cpuWidth,CpuIndicators.PreferredHeight);
        y+=24;
        Place(_status,0,y,half,20);
        Place(_mode,right,y,full-cpuWidth-right-gap,20);
        y+=21;
        for(int i=0;i<_exchange.Length;i++)
            Place(_exchange[i],i%2*right,y+i/2*lampHeight,half,lampHeight);
        y+=(_exchange.Length+1)/2*lampHeight+3;
        const int resetWidth=158,resetHeight=34;
        Place(_alarm,0,y,full-resetWidth-gap,resetHeight);
        Place(_reset,full-resetWidth,y,resetWidth,resetHeight);
        y+=resetHeight+3;
        Place(_manual,0,y,full,30);
        y+=32;
        int inputWidth=(full-gap)*2/5,outputsLeft=inputWidth+gap;
        int outputWidth=(full-outputsLeft-gap)/2;
        Place(_inputsTitle,0,y,inputWidth,20);
        Place(_outputsTitle,outputsLeft,y,full-outputsLeft,20);
        y+=21;
        for(int i=0;i<_inputs.Count;i++)
            Place(_inputs[i],0,y+i*lampHeight,inputWidth,lampHeight);
        for(int i=0;i<_outputs.Count;i++) {
            int x=outputsLeft+i%2*(outputWidth+gap),top=y+i/2*outputRow;
            Place(_outputs[i].State,x,top,outputWidth,lampHeight);
            Place(_outputs[i].Command,x,top+lampHeight+1,outputWidth,buttonHeight);
        }
        Place(_empty,0,y,full,20);
    }

    internal void CheckLayout() {
        PerformLayout();
        LayoutAudit.Check(this);
        _cpu.CheckLayout();
        if(_manual.Height<_manual.PreferredSize.Height||_manual.Width<_manual.PreferredSize.Width)
            throw new InvalidOperationException("Manual control checkbox caption is clipped.");
        if (_outputs.Any(row=>row.Command.Height<44)) throw new InvalidOperationException("Service touch controls are too small.");
        if (AutoScroll||HorizontalScroll.Visible||VerticalScroll.Visible) throw new InvalidOperationException("Service equipment must fit without scrolling.");
    }

    internal static void CheckResponsiveLayout() {
        using var card=new ServiceEquipmentCard("ПОДДОН 1");
        foreach (var size in new[]{new Size(430,ContentHeight),new Size(500,560),new Size(620,820)}) {
            card.Size=size;
            card.CreateControl();
            card.CheckLayout();
        }
    }
    internal void CheckStaleSignals(PlcView? plc,PlcServiceIoView? io) {
        if(plc is null||io is null)return;
        SetView(plc,io,true,true);
        int inputs=_inputs.Count,outputs=_outputs.Count;
        SetView(plc,new(io.PlcId,false,[],[]),false,true);
        if(_mode.Active is not null||_exchange.Any(s=>s.Active is not null)||_inputs.Any(s=>s.Active is not null)||_outputs.Any(o=>o.Command.Enabled||o.State.Active is not null))
            throw new InvalidOperationException("Lost service connection retained active signal indicators or enabled output commands.");
        if(_inputs.Count!=inputs||_outputs.Count!=outputs)throw new InvalidOperationException("A lost connection removed the signal names instead of showing unknown lamps.");
        SetView(plc,io,true,false);
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}
