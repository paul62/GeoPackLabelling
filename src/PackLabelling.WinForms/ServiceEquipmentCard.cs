using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ServiceEquipmentCard : BorderPanel {
    private readonly Label _title,_status=Theme.Label("НЕТ СВЯЗИ",14,true),_mode=Theme.Label("СЕРВИСНЫЙ РЕЖИМ: ВЫКЛ",15),
        _inputsTitle=Theme.Label("ВХОДЫ",15,true),_outputsTitle=Theme.Label("ВЫХОДЫ",15,true),_empty=Theme.Label("Сигналы пока не считаны",15);
    private readonly List<SignalLamp> _inputs=[];
    private readonly Label _heartbeat=Theme.Label("HEARTBEAT: —",14),_replyAge=Theme.Label("Ответ ПЛК: ещё не получен",14);
    private readonly SignalLamp _cpuError=new(){Text="ERROR",Alarm=true,Font=Theme.Font(14)};
    private readonly Label _cpu=Theme.Label("ЦПУ: неизвестно",14);
    private readonly Label _alarm=Theme.Label("Нет данных об авариях",15);
    private readonly SignalLamp[] _exchange=Enumerable.Range(0,10).Select(i=>new SignalLamp{Alarm=i==5,Font=Theme.Font(14)}).ToArray();
    private readonly List<(SignalLamp State,Button Command)> _outputs=[];
    private string[] _inputNames=[],_outputNames=[];
    private PlcServiceIoView? _view;
    private bool _canWrite,_hasLine;
    private readonly ToolTip _notes=new();
    private readonly LineSignalsPanel _line=new(){Visible=false};
    public Func<string,string,bool,Task>? OutputRequested;
    public ServiceEquipmentCard(string title) {
        _title=Theme.Label(title,19,true);_status.ForeColor=Theme.Red;Name="Service"+title.Replace(" ","");
        Controls.AddRange([_line,_title,_status,_heartbeat,_replyAge,_cpu,_cpuError,.._exchange,_alarm,_mode,_inputsTitle,_outputsTitle,_empty]);
        Rebuild(["Дома","Этикетка","Подушка","Нижнее положение"],["Поддув","Вакуум","Вперёд","Назад"]);
        _empty.Visible=false;
    }
    internal void SetLine(PlcView? plc,bool online,string productCode) {
        _hasLine=plc is not null;_line.Visible=_hasLine;_line.SetView(plc,online,productCode);PerformLayout();
    }
    internal void SetCpuBlinkPhase(bool dimmed) {
        _cpuError.SetBlinkPhase(dimmed);
        _line.SetCpuBlinkPhase(dimmed);
    }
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
        _status.ForeColor=status==PlcCommunicationState.Running?Theme.Green:Theme.Red;
        var now=DateTimeOffset.UtcNow;
        _cpu.Text=PlcCpuText.Display(plc,online,now);
        _cpu.ForeColor=CpuModeColor(PlcCpuText.CurrentMode(plc,online,now));
        _cpuError.Active=PlcCpuText.ErrorActive(plc,online);
        _notes.SetToolTip(_cpu,PlcCpuText.Diagnostics(plc,online));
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
        const int inset=10,gap=8,titleHeight=24,detailHeight=22,heartbeatHeight=34,lampHeight=22,buttonHeight=44;
        int full=Math.Max(1,ClientSize.Width-2*inset),half=Math.Max(1,(full-gap)/2),right=half+gap;
        int equipmentTop=_hasLine?LineSignalsPanel.ContentHeight+12:8;
        int signalRows=(_exchange.Length+1)/2;
        int outputRows=Math.Max(1,(_outputs.Count+1)/2);
        int ioMin=Math.Max(_inputs.Count*lampHeight,outputRows*(lampHeight+buttonHeight+2));
        int fixedHeight=titleHeight+detailHeight+heartbeatHeight+2+2*detailHeight;
        int extra=Math.Max(0,ClientSize.Height-equipmentTop-inset-fixedHeight-signalRows*lampHeight-ioMin);
        int lineExtra=_hasLine?extra/4:0;
        int signalHeight=signalRows*lampHeight+(extra-lineExtra)/3;
        int ioHeight=ioMin+extra-lineExtra-(signalHeight-signalRows*lampHeight);

        _line.SetBounds(inset,6,full,LineSignalsPanel.ContentHeight+lineExtra);
        int y=equipmentTop+lineExtra;
        void Place(Control control,int x,int top,int width,int height) =>
            control.SetBounds(inset+x,top,Math.Max(1,width),height);
        Place(_title,0,y,half,titleHeight);
        Place(_status,right,y,half,titleHeight);
        y+=titleHeight;
        const int cpuWidth=121,errorWidth=98;
        int cpuLeft=Math.Max(1,full-cpuWidth-errorWidth-gap);
        Place(_replyAge,0,y,cpuLeft-gap,detailHeight);
        Place(_cpu,cpuLeft,y,cpuWidth,detailHeight);
        Place(_cpuError,full-errorWidth,y,errorWidth,detailHeight);
        y+=detailHeight;
        Place(_heartbeat,0,y,full,heartbeatHeight);
        y+=heartbeatHeight+2;
        for(int i=0;i<_exchange.Length;i++) {
            int row=i/2,top=row*signalHeight/signalRows,bottom=(row+1)*signalHeight/signalRows;
            Place(_exchange[i],i%2*right,y+top,half,bottom-top);
        }
        y+=signalHeight;
        Place(_alarm,0,y,half,detailHeight);
        Place(_mode,right,y,full-right,detailHeight);
        y+=detailHeight;
        int inputWidth=Math.Max(1,(full-gap)*2/5),outputsLeft=inputWidth+gap;
        int outputWidth=Math.Max(1,(full-outputsLeft-gap)/2);
        Place(_inputsTitle,0,y,inputWidth,detailHeight);
        Place(_outputsTitle,outputsLeft,y,full-outputsLeft,detailHeight);
        y+=detailHeight;
        for(int i=0;i<_inputs.Count;i++) {
            int top=i*ioHeight/_inputs.Count,bottom=(i+1)*ioHeight/_inputs.Count;
            Place(_inputs[i],0,y+top,inputWidth,bottom-top);
        }
        for(int i=0;i<_outputs.Count;i++) {
            var output=_outputs[i];int row=i/2;
            int x=outputsLeft+i%2*(outputWidth+gap),top=row*ioHeight/outputRows,bottom=(row+1)*ioHeight/outputRows;
            Place(output.State,x,y+top,outputWidth,bottom-top-buttonHeight-2);
            Place(output.Command,x,y+bottom-buttonHeight-2,outputWidth,buttonHeight);
        }
        Place(_empty,0,y,full,detailHeight);
    }

    internal static Color CpuModeColor(PlcCpuMode mode)=>mode switch {
        PlcCpuMode.Run=>Theme.Green,PlcCpuMode.Stop=>Color.DarkOrange,_=>Theme.Muted
    };

    internal void CheckLayout() {
        PerformLayout();
        LayoutAudit.Check(this);
        if (_hasLine) LayoutAudit.Check(_line);
        if (_outputs.Any(row=>row.Command.Height<44)) throw new InvalidOperationException("Service touch controls are too small.");
        if (AutoScroll||HorizontalScroll.Visible||VerticalScroll.Visible) throw new InvalidOperationException("Service equipment must fit without scrolling.");
    }

    internal static void CheckResponsiveLayout() {
        using var card=new ServiceEquipmentCard("ПОДДОН 1");
        card.SetLine(new("line",PlcRole.PalletLine,true,DateTimeOffset.UtcNow,null,PlcExecutionState.Running),true,"00000001");
        foreach (var size in new[]{new Size(430,524),new Size(500,560),new Size(620,820)}) {
            card.Size=size;
            card.CreateControl();
            card.CheckLayout();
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
