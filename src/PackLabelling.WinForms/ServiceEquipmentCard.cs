using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ServiceEquipmentCard : BorderPanel {
    private readonly Label _title,_status=Theme.Label("НЕТ СВЯЗИ",14,true),
        _inputsTitle=Theme.Label("ВХОДЫ",15,true),_outputsTitle=Theme.Label("ВЫХОДЫ",15,true),_empty=Theme.Label("Сигналы пока не считаны",15);
    private readonly List<SignalLamp> _inputs=[];
    private readonly Label _heartbeat=Theme.Label("HEARTBEAT: —",14),_replyAge=Theme.Label("Ответ ПЛК: ещё не получен",14);
    private readonly CpuIndicators _cpu=new();
    private readonly SignalLamp _mode=new(){Text="СЕРВИСНЫЙ РЕЖИМ",Font=Theme.Font(14)};
    private readonly Label _alarm=Theme.Label("Нет данных об авариях",15);
    private readonly SignalLamp[] _exchange=Enumerable.Range(0,10).Select(i=>new SignalLamp{Alarm=i==5,Font=Theme.Font(14)}).ToArray();
    private readonly List<(SignalLamp State,Button Command)> _outputs=[];
    private string[] _inputNames=[],_outputNames=[];
    private PlcServiceIoView? _view;
    private bool _canWrite;
    internal const int ContentHeight=368;
    private readonly ToolTip _notes=new();
    public Func<string,string,bool,Task>? OutputRequested;
    public ServiceEquipmentCard(string title) {
        _title=Theme.Label(title,16,true);_status.ForeColor=Theme.Red;Name="Service"+title.Replace(" ","");
        Controls.AddRange([_title,_status,_heartbeat,_replyAge,_cpu,.._exchange,_alarm,_mode,_inputsTitle,_outputsTitle,_empty]);
        Rebuild(["Дома","Этикетка","Подушка","Нижнее положение"],["Поддув","Вакуум","Вперёд","Назад"]);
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
    public void SetView(PlcView? plc,PlcServiceIoView? io,bool online,bool canWrite) {
        string[] inputNames=(io?.Inputs??[]).Select(x=>x.Name).ToArray(),outputNames=(io?.Outputs??[]).Select(x=>x.Name).ToArray();
        bool retainNames=(!online||plc?.CanCommand!=true)&&inputNames.Length==0&&outputNames.Length==0;
        if(!retainNames&&(!_inputNames.SequenceEqual(inputNames)||!_outputNames.SequenceEqual(outputNames)))Rebuild(inputNames,outputNames);
        _view=io;_canWrite=canWrite;
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _status.Text=DeviceAvailabilityText.Plc(status).ToUpperInvariant();
        _status.ForeColor=status==PlcCommunicationState.Running?Theme.Green:status==PlcCommunicationState.NoConnection?Theme.Red:Color.DarkOrange;
        var now=DateTimeOffset.UtcNow;
        _cpu.SetView(plc,online,now);
        _notes.SetToolTip(_status,(online?plc?.Error:"Нет связи со службой")+"\n"+DeviceAvailabilityText.Details(plc?.Availability));
        bool known=online&&plc?.CanCommand==true&&io is not null;
        _heartbeat.Text=PlcExchangeText.Counters(plc,online)+"\n"+PlcExchangeText.PcAcknowledgement(plc,online);
        _heartbeat.ForeColor=!online||plc?.CanCommand!=true||plc.Exchange?.PcHeartbeatHealthy==false?Theme.Red:
            plc.Exchange?.PcHeartbeat is not null&&plc.Exchange.PcHeartbeatHealthy==true?Theme.Green:Color.DarkOrange;
        _replyAge.Text=PlcExchangeText.ReplyAge(plc,DateTimeOffset.UtcNow);
        _replyAge.ForeColor=online&&plc?.CanCommand==true?Theme.Ink:Theme.Red;
        _notes.SetToolTip(_replyAge,"Последний успешный ответ протокола ПЛК: "+(plc is null||plc.LastSeen==DateTimeOffset.MinValue?"ещё не получен":plc.LastSeen.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss.fff"))+
            "\nПоследняя успешная отправка состояния ПК: "+(plc?.Exchange?.PcStatusSentUtc?.ToLocalTime().ToString("HH:mm:ss.fff")??"—"));
        string[] names=["Запрос","Готов","Этикетка готова","Запрос нанесения","Печать завершена","Авария","ПК → маркировка","ПК → автоприём","Heartbeat ПЛК","Heartbeat ПК"];
        for(int i=0;i<_exchange.Length;i++) {
            bool? active=!known?null:i==6?plc?.Exchange?.MarkingEnabled:i==7?plc?.Exchange?.AutomaticEnabled:i==8?true:i==9?plc?.Exchange?.PcHeartbeatHealthy:plc?.Exchange?.Signals.FirstOrDefault(s=>s.Name==names[i])?.Active;
            _exchange[i].Text=names[i];_exchange[i].Active=active;
        }
        _mode.Active=known?io!.ServiceModeActive:null;
        for(int i=0;i<_inputs.Count;i++) {
            var signal=io?.Inputs.FirstOrDefault(s=>s.Name==_inputNames[i]);_inputs[i].Active=known?signal?.Active:null;
        }
        for(int i=0;i<_outputs.Count;i++) {
            var signal=io?.Outputs.FirstOrDefault(s=>s.Name==_outputNames[i]);var row=_outputs[i];
            row.State.Active=known?signal?.Active:null;
            row.Command.Text=(signal?.Requested??signal?.Active)==true?"ВЫКЛЮЧИТЬ":"ВКЛЮЧИТЬ";row.Command.Enabled=known&&canWrite&&signal is not null;
        }
        _empty.Visible=_inputs.Count==0&&_outputs.Count==0;
    }
    private void Rebuild(string[] inputs,string[] outputs) {
        SuspendLayout();
        try {
            foreach(var input in _inputs)input.Dispose();
            foreach(var output in _outputs){output.State.Dispose();output.Command.Dispose();}
            _inputs.Clear();_outputs.Clear();_inputNames=inputs;_outputNames=outputs;
            foreach(string name in inputs){var label=new SignalLamp{Text=name,Font=Theme.Font(14)};_inputs.Add(label);Controls.Add(label);}
            foreach(string name in outputs) {
                var state=new SignalLamp{Text=name,Font=Theme.Font(15),AccessibleName=name};
                var command=Theme.Button("ВКЛЮЧИТЬ");command.Font=Theme.Font(15);command.AccessibleName=name;command.Enabled=false;
                string captured=name;
                command.Click+=async(_,_)=> {
                    var view=_view;var signal=view?.Outputs.FirstOrDefault(x=>x.Name==captured);
                    if(!_canWrite||view is null||signal is null||OutputRequested is null)return;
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
        Place(_cpu,full-cpuWidth,y,cpuWidth,23);
        y+=24;
        Place(_status,0,y,half,20);
        Place(_replyAge,right,y,full-right,20);
        y+=21;
        Place(_heartbeat,0,y,full,33);
        y+=35;
        for(int i=0;i<_exchange.Length;i++)
            Place(_exchange[i],i%2*right,y+i/2*lampHeight,half,lampHeight);
        y+=(_exchange.Length+1)/2*lampHeight+3;
        Place(_alarm,0,y,half,21);
        Place(_mode,right,y,full-right,21);
        y+=23;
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
        LayoutAudit.Check(_cpu);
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
        if(!_heartbeat.Text.Contains(plc.Heartbeat?.ToString()??"",StringComparison.Ordinal))throw new InvalidOperationException("PLC heartbeat counter is missing.");
        int inputs=_inputs.Count,outputs=_outputs.Count;
        SetView(plc,new(io.PlcId,false,[],[]),false,true);
        if(_heartbeat.Text.Contains("HB ПЛК",StringComparison.Ordinal)||_mode.Active is not null||_exchange.Any(s=>s.Active is not null)||_inputs.Any(s=>s.Active is not null)||_outputs.Any(o=>o.Command.Enabled||o.State.Active is not null))
            throw new InvalidOperationException("Lost service connection retained active signal indicators or enabled output commands.");
        if(_inputs.Count!=inputs||_outputs.Count!=outputs)throw new InvalidOperationException("A lost connection removed the signal names instead of showing unknown lamps.");
        SetView(plc,io,true,false);
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}
