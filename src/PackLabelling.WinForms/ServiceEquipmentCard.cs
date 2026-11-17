using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ServiceEquipmentCard : BorderPanel {
    private readonly Label _title,_status=Theme.Label("НЕТ СВЯЗИ",14,true),_mode=Theme.Label("СЕРВИСНЫЙ РЕЖИМ: ВЫКЛ",17),
        _inputsTitle=Theme.Label("ВХОДЫ",18,true),_outputsTitle=Theme.Label("ВЫХОДЫ",18,true),_empty=Theme.Label("Сигналы пока не считаны",18);
    private readonly List<SignalLamp> _inputs=[];
    private readonly Label _heartbeat=Theme.Label("HEARTBEAT: —",16),_replyAge=Theme.Label("Ответ ПЛК: ещё не получен",16);
    private readonly Label _cpu=Theme.Label("ЦПУ: неизвестно",16);
    private readonly SignalLamp[] _exchange=Enumerable.Range(0,10).Select(i=>new SignalLamp{Alarm=i==5}).ToArray();
    private readonly List<(Label Name,SignalLamp State,Button Command)> _outputs=[];
    private string[] _inputNames=[],_outputNames=[];
    private PlcServiceIoView? _view;
    private bool _canWrite;
    private readonly ToolTip _notes=new();
    private readonly LineSignalsPanel _line=new(){Visible=false};
    public Func<string,string,bool,Task>? OutputRequested;
    public ServiceEquipmentCard(string title) {
        _title=Theme.Label(title,24,true);_status.ForeColor=Theme.Red;Name="Service"+title.Replace(" ","");AutoScroll=true;
        Controls.AddRange([_line,_title,_status,_heartbeat,_replyAge,_cpu,.._exchange,_mode,_inputsTitle,_outputsTitle,_empty]);
        Rebuild(["Дома","Этикетка","Подушка","Нижнее положение"],["Поддув","Вакуум","Вперёд","Назад"]);
        _empty.Visible=false;
    }
    internal void SetLine(PlcView? plc,bool online,string productCode) {
        _line.Visible=plc is not null;_line.SetView(plc,online,productCode);PerformLayout();
    }
    public void SetView(PlcView? plc,PlcServiceIoView? io,bool online,bool canWrite) {
        string[] inputNames=(io?.Inputs??[]).Select(x=>x.Name).ToArray(),outputNames=(io?.Outputs??[]).Select(x=>x.Name).ToArray();
        bool retainNames=(!online||plc?.CanCommand!=true)&&inputNames.Length==0&&outputNames.Length==0;
        if(!retainNames&&(!_inputNames.SequenceEqual(inputNames)||!_outputNames.SequenceEqual(outputNames)))Rebuild(inputNames,outputNames);
        _view=io;_canWrite=canWrite;
        var status=online?plc?.Communication??PlcCommunicationState.NoConnection:PlcCommunicationState.NoConnection;
        _status.Text=DeviceAvailabilityText.Plc(status).ToUpperInvariant();
        _status.ForeColor=status==PlcCommunicationState.Running?Theme.Green:Theme.Red;
        _cpu.Text=PlcCpuText.Display(plc,online,DateTimeOffset.UtcNow);
        _notes.SetToolTip(_cpu,plc?.Cpu?.Error??"Фактический режим CPU через S7 ReadStatus.");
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
        const int inset=12,gap=8;
        int w=ClientSize.Width;var scroll=AutoScrollPosition;
        int lineHeight=_line.Visible?LineSignalsPanel.ContentHeight+12:0;
        _line.SetBounds(inset+scroll.X,8+scroll.Y,Math.Max(1,w-24),LineSignalsPanel.ContentHeight);
        void Place(Control c,int x,int y,int width,int height)=>c.SetBounds(x+scroll.X,y+scroll.Y+lineHeight,Math.Max(1,width),height);
        Place(_title,inset,8,w-278,36);Place(_status,w-254,12,242,30);
        Place(_heartbeat,inset,48,w-24,50);Place(_replyAge,inset,102,w-186,24);Place(_cpu,w-166,102,154,24);
        int exchangeWidth=Math.Max(1,(w-2*inset-gap)/2);
        for(int i=0;i<_exchange.Length;i++)Place(_exchange[i],inset+(i%2)*(exchangeWidth+gap),132+i/2*28,exchangeWidth,26);
        Place(_mode,inset,278,w-24,26);Place(_inputsTitle,inset,312,w-24,26);
        int inputRows=(_inputs.Count+1)/2,inputWidth=Math.Max(1,(w-2*inset-gap)/2);
        for(int i=0;i<_inputs.Count;i++)Place(_inputs[i],inset+(i%2)*(inputWidth+gap),346+(i/2)*32,inputWidth,28);
        int outputTop=354+inputRows*32;
        Place(_outputsTitle,inset,outputTop,w-24,26);outputTop+=34;
        for(int i=0;i<_outputs.Count;i++) {
            var row=_outputs[i];int y=outputTop+i*64;
            Place(row.Name,inset,y,w-192,24);Place(row.State,inset,y+28,w-192,24);
            Place(row.Command,w-164,y,152,56);
        }
        Place(_empty,inset,450,w-24,56);
        AutoScrollMinSize=new(0,lineHeight+Math.Max(518,outputTop+_outputs.Count*64+12));
    }
    internal void CheckLayout() {
        PerformLayout();var scroll=AutoScrollPosition;
        var content=new Rectangle(0,0,ClientSize.Width,Math.Max(ClientSize.Height,AutoScrollMinSize.Height));
        var controls=Controls.Cast<Control>().Where(c=>c.Visible).ToArray();
        foreach(var control in controls) {
            var r=control.Bounds;r.Offset(-scroll.X,-scroll.Y);
            if(!content.Contains(r))throw new InvalidOperationException("Service control is outside its scrollable column.");
        }
        for(int i=0;i<controls.Length;i++)for(int j=i+1;j<controls.Length;j++)
            if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))throw new InvalidOperationException("Service controls overlap: "+controls[i].GetType().Name+" / "+controls[j].GetType().Name);
        foreach(var button in _outputs.Select(x=>x.Command))if(button.Height<56)throw new InvalidOperationException("Service touch controls are too small.");
        if(HorizontalScroll.Visible)throw new InvalidOperationException("Service equipment must not scroll horizontally.");
    }
    internal static void CheckResponsiveLayout() {
        using var card=new ServiceEquipmentCard("ПОДДОН 1");
        card.SetLine(new("line",PlcRole.PalletLine,true,DateTimeOffset.UtcNow,null,PlcExecutionState.Running),true,"00000001");
        foreach(var size in new[]{new Size(430,460),new Size(500,600),new Size(620,820)}) {
            card.Size=size;card.CreateControl();card.AutoScrollPosition=Point.Empty;card.CheckLayout();
            card.AutoScrollPosition=new Point(0,10000);card.CheckLayout();
            if(card._outputs.Count>0&&!card.ClientRectangle.IntersectsWith(card._outputs[^1].Command.Bounds))
                throw new InvalidOperationException($"Last service output cannot be reached by scrolling: viewport={card.ClientRectangle}, position={card.AutoScrollPosition}, content={card.AutoScrollMinSize}, button={card._outputs[^1].Command.Bounds}.");
        }
    }
    internal void CheckStaleSignals(PlcView? plc,PlcServiceIoView? io) {
        _line.CheckUnknown(plc);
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
