using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ServiceEquipmentCard : BorderPanel {
    private readonly Label _title,_status=Theme.Label("НЕТ СВЯЗИ",14,true),_mode=Theme.Label("СЕРВИСНЫЙ РЕЖИМ: ВЫКЛ",17),
        _inputsTitle=Theme.Label("ВХОДЫ",18,true),_outputsTitle=Theme.Label("ВЫХОДЫ",18,true),_empty=Theme.Label("Сигналы пока не считаны",18);
    private readonly List<SignalLamp> _inputs=[];
    private readonly Label _heartbeat=Theme.Label("HEARTBEAT: —",16),_replyAge=Theme.Label("Ответ ПЛК: ещё не получен",16);
    private readonly SignalLamp[] _exchange=Enumerable.Range(0,10).Select(i=>new SignalLamp{Alarm=i==5}).ToArray();
    private readonly List<(Label Name,SignalLamp State,Button Command)> _outputs=[];
    private string[] _inputNames=[],_outputNames=[];
    private PlcServiceIoView? _view;
    private bool _canWrite;
    private readonly ToolTip _notes=new();
    public Func<string,string,bool,Task>? OutputRequested;
    public ServiceEquipmentCard(string title) {
        _title=Theme.Label(title,24,true);_status.ForeColor=Theme.Red;Name="Service"+title.Replace(" ","");AutoScroll=false;
        Controls.AddRange([_title,_status,_heartbeat,_replyAge,.._exchange,_mode,_inputsTitle,_outputsTitle,_empty]);
        Rebuild(["Дома","Этикетка","Подушка","Нижнее положение"],["Поддув","Вакуум","Вперёд","Назад"]);
        _empty.Visible=false;
    }
    public void SetView(PlcView? plc,PlcServiceIoView? io,bool online,bool canWrite) {
        string[] inputNames=(io?.Inputs??[]).Select(x=>x.Name).ToArray(),outputNames=(io?.Outputs??[]).Select(x=>x.Name).ToArray();
        bool retainNames=(!online||plc?.CanCommand!=true)&&inputNames.Length==0&&outputNames.Length==0;
        if(!retainNames&&(!_inputNames.SequenceEqual(inputNames)||!_outputNames.SequenceEqual(outputNames)))Rebuild(inputNames,outputNames);
        _view=io;_canWrite=canWrite;
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _status.Text=DeviceAvailabilityText.Plc(status).ToUpperInvariant();
        _status.ForeColor=status==PlcCommunicationState.Running?Theme.Green:status is PlcCommunicationState.Stopped or PlcCommunicationState.Checking or PlcCommunicationState.AwaitingHeartbeat?Color.DarkOrange:Theme.Red;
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
        _mode.Text="СЕРВИСНЫЙ РЕЖИМ: "+(!known?"—":io!.ServiceModeActive?"ВКЛ":"ВЫКЛ");
        for(int i=0;i<_inputs.Count;i++) {
            var signal=io?.Inputs.FirstOrDefault(s=>s.Name==_inputNames[i]);_inputs[i].Active=known?signal?.Active:null;
        }
        for(int i=0;i<_outputs.Count;i++) {
            var signal=io?.Outputs.FirstOrDefault(s=>s.Name==_outputNames[i]);var row=_outputs[i];
            row.State.Active=known?signal?.Active:null;
            row.Command.Text=signal?.Active==true?"ВЫКЛЮЧИТЬ":"ВКЛЮЧИТЬ";row.Command.Enabled=known&&canWrite&&signal is not null;
        }
        _empty.Visible=_inputs.Count==0&&_outputs.Count==0;
    }
    private void Rebuild(string[] inputs,string[] outputs) {
        SuspendLayout();
        try {
            foreach(var input in _inputs)input.Dispose();
            foreach(var output in _outputs){output.Name.Dispose();output.State.Dispose();output.Command.Dispose();}
            _inputs.Clear();_outputs.Clear();_inputNames=inputs;_outputNames=outputs;
            foreach(string name in inputs){var label=new SignalLamp{Text=name,Font=Theme.Font(18)};_inputs.Add(label);Controls.Add(label);}
            foreach(string name in outputs) {
                var label=Theme.Label(name,19);var state=new SignalLamp{Font=Theme.Font(18),AccessibleName=name};var command=Theme.Button("ВКЛЮЧИТЬ");command.Font=Theme.Font(18);command.Enabled=false;
                string captured=name;
                command.Click+=async(_,_)=> {
                    var view=_view;var signal=view?.Outputs.FirstOrDefault(x=>x.Name==captured);
                    if(!_canWrite||view is null||signal is null||OutputRequested is null)return;
                    await OutputRequested(view.PlcId,captured,!signal.Active);
                };
                _outputs.Add((label,state,command));Controls.AddRange([label,state,command]);
            }
        } finally{ResumeLayout(true);}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_title is null)return;
        const int inset=12,gap=6;
        _title.SetBounds(inset,8,Math.Max(1,Width-278),36);_status.SetBounds(Width-254,12,242,30);
        _heartbeat.SetBounds(inset,48,Math.Max(1,Width-24),50);_replyAge.SetBounds(inset,102,Math.Max(1,Width-24),24);
        int exchangeWidth=Math.Max(1,(Width-2*inset-gap)/2);
        for(int i=0;i<_exchange.Length;i++)_exchange[i].SetBounds(inset+(i%2)*(exchangeWidth+gap),132+i/2*26,exchangeWidth,24);
        _mode.SetBounds(inset,266,Math.Max(1,Width-24),26);_inputsTitle.SetBounds(inset,298,Math.Max(1,Width-24),26);
        int inputRows=(_inputs.Count+1)/2,inputWidth=Math.Max(1,(Width-2*inset-gap)/2);
        for(int i=0;i<_inputs.Count;i++)_inputs[i].SetBounds(inset+(i%2)*(inputWidth+gap),328+(i/2)*30,inputWidth,28);
        int outputTop=334+inputRows*30;
        _outputsTitle.SetBounds(inset,outputTop,Math.Max(1,Width-24),26);outputTop+=32;
        for(int i=0;i<_outputs.Count;i++) {
            var row=_outputs[i];int y=outputTop+i*56;
            row.Name.SetBounds(inset,y,Math.Max(1,Width-180),24);row.State.SetBounds(inset,y+26,Math.Max(1,Width-180),24);
            row.Command.SetBounds(Width-156,y,144,56);
        }
        _empty.SetBounds(inset,440,Math.Max(1,Width-24),56);
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        PerformLayout();
        if(AutoScroll||VerticalScroll.Visible||HorizontalScroll.Visible)throw new InvalidOperationException("Service equipment must not scroll.");
        foreach(var button in _outputs.Select(x=>x.Command))if(button.Height<56||!ClientRectangle.Contains(button.Bounds))throw new InvalidOperationException("Service touch controls must fit their equipment column.");
        foreach(var label in _inputs)if(!ClientRectangle.Contains(label.Bounds))throw new InvalidOperationException("Service input is clipped.");
    }
    internal void CheckStaleSignals(PlcView? plc,PlcServiceIoView? io) {
        if(plc is null||io is null)return;
        SetView(plc,io,true,true);
        if(!_heartbeat.Text.Contains(plc.Heartbeat?.ToString()??"",StringComparison.Ordinal))throw new InvalidOperationException("PLC heartbeat counter is missing.");
        int inputs=_inputs.Count,outputs=_outputs.Count;
        SetView(plc,new(io.PlcId,false,[],[]),false,true);
        if(_heartbeat.Text.Contains("HB ПЛК",StringComparison.Ordinal)||_exchange.Any(s=>s.Active is not null)||_inputs.Any(s=>s.Active is not null)||_outputs.Any(o=>o.Command.Enabled||o.State.Active is not null))
            throw new InvalidOperationException("Lost service connection retained active signal indicators or enabled output commands.");
        if(_inputs.Count!=inputs||_outputs.Count!=outputs)throw new InvalidOperationException("A lost connection removed the signal names instead of showing unknown lamps.");
        SetView(plc,io,true,false);
    }
    protected override void Dispose(bool disposing){if(disposing)_notes.Dispose();base.Dispose(disposing);}
}
