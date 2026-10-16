using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class MainForm : Form {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop=new();
    private readonly Dictionary<MarkerId,CancellationTokenSource> _previewStops=new();
    private readonly Dictionary<MarkerId,string> _previewKeys=new();
    private LabelPreviewData? _rollImage,_palletImage,_palletSide2Image;
    private readonly LabelPreview _palletSide2Cache=new(UnitKind.Pallet);
    private Task? _pump;
    private UiSnapshot? _snapshot;
    private bool _online,_sending,_history;
    private long _journalVersion=-1;
    private JournalEntry[] _rows=[];
    private readonly Button _start=Theme.Button("Пуск"),_pause=Theme.Button("Пауза"),_productButton=Theme.Button("Продукт"),
        _templates=Theme.Button("Шаблоны"),_journalButton=Theme.Button("Журнал"),_settings=Theme.Button("Настройки"),
        _events=Theme.Button("События"),_printHistory=Theme.Button("История печати");
    private readonly Label _rollPlc=Theme.Label("● ПЛК рулонов"),_palletPlc=Theme.Label("● ПЛК поддонов"),_database=Theme.Label("PostgreSQL: —\nMS SQL: —",16);
    private readonly BorderPanel _product=new(),_roll=new(),_pallet=new(),_journal=new();
    private readonly Label _productCaption=Theme.Label("Продукт",18,true),_productName=Theme.Label("—",27,true);
    private readonly Label[] _productLabels=[Theme.Label("Код продукции",18),Theme.Label("Партия",18),Theme.Label("Дата партии",18)];
    private readonly Label[] _productValues=[Theme.Label("—",25,true),Theme.Label("—",25,true),Theme.Label("—",25,true)];
    private readonly Label _rollTitle=Theme.Label("Рулон",32,true),_palletTitle=Theme.Label("Поддон",32,true),_journalTitle=Theme.Label("Журнал",22,true);
    private readonly Label[] _rollLabels=[Theme.Label("Рулон №",16),Theme.Label("Длина",16),Theme.Label("Копий",16)];
    private readonly Label[] _rollValues=[Theme.Label("—",22,true),Theme.Label("—",22,true),Theme.Label("1",22,true)];
    private readonly Label[] _palletLabels=[Theme.Label("Поддон №",18),Theme.Label("В поддоне",18),Theme.Label("Копий",18)];
    private readonly Label[] _palletValues=[Theme.Label("—",24,true),Theme.Label("—",24,true),Theme.Label("2",24,true)];
    private readonly LabelPreview _rollPreview=new(UnitKind.Roll),_palletPreview=new(UnitKind.Pallet);
    private readonly MarkerControl _rollMarker=new(MarkerId.Roll,false),_pallet1=new(MarkerId.PalletSide1,true),_pallet2=new(MarkerId.PalletSide2,true);
    private readonly DataGridView _grid=new();

    public MainForm(string pipeName) {
        Text="PackLabelling — маркировка продукции";
        AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        MinimumSize=new(1600,1018);StartPosition=FormStartPosition.CenterScreen;WindowState=FormWindowState.Maximized;
        DoubleBuffered=true;
        Controls.AddRange([_start,_pause,_productButton,_templates,_journalButton,_settings,_rollPlc,_palletPlc,_database,_product,_roll,_pallet,_journal]);
        _product.Controls.AddRange([_productCaption,_productName,.._productLabels,.._productValues]);
        _roll.Controls.AddRange([_rollTitle,.._rollLabels,.._rollValues,_rollPreview,_rollMarker]);
        _pallet.Controls.AddRange([_palletTitle,.._palletLabels,.._palletValues,_palletPreview,_pallet1,_pallet2]);
        _journal.Controls.AddRange([_journalTitle,_events,_printHistory,_grid]);
        foreach(var l in _productLabels.Concat(_rollLabels).Concat(_palletLabels))l.ForeColor=Theme.Muted;
        _grid.ReadOnly=true;_grid.VirtualMode=true;_grid.AllowUserToAddRows=false;_grid.AllowUserToDeleteRows=false;
        _grid.RowHeadersVisible=false;_grid.BackgroundColor=Color.White;_grid.BorderStyle=BorderStyle.None;_grid.GridColor=Theme.Edge;
        _grid.Font=Theme.Font(20);_grid.RowTemplate.Height=28;_grid.ColumnHeadersVisible=false;
        _grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;_grid.MultiSelect=false;
        foreach(var caption in new[]{"Время","Зона","Событие","Состояние"})_grid.Columns.Add(caption,caption);
        _grid.Columns[0].Width=108;_grid.Columns[1].Width=250;_grid.Columns[2].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;_grid.Columns[3].Width=120;
        _grid.CellValueNeeded+=(_,e)=> {
            if(e.RowIndex>=_rows.Length)return;var r=_rows[e.RowIndex];
            e.Value=e.ColumnIndex switch{0=>r.Time.ToLocalTime().ToString("HH:mm:ss"),1=>r.Zone,2=>r.Message,3=>r.State,_=>""};
        };
        _start.Click+=async(_,_)=>await SendAsync(CommandKind.Start);
        _pause.Click+=async(_,_)=>await SendAsync(CommandKind.Pause);
        _productButton.Click+=async(_,_)=>{
            string? code=TouchDialogs.Product(this,_snapshot?.Product.Code??"");
            if(code is not null)await SendAsync(CommandKind.SelectProduct,productCode:code);
        };
        _templates.Click+=(_,_)=>TouchDialogs.Previews(this,_rollImage,_palletImage,_palletSide2Image);
        _journalButton.Click+=(_,_)=>TouchDialogs.Journal(this,_snapshot,_history);
        _settings.Click+=(_,_)=>TouchDialogs.Settings(this,_snapshot);
        _events.Click+=(_,_)=>{_history=false;UpdateJournal(true);};
        _printHistory.Click+=(_,_)=>{_history=true;UpdateJournal(true);};
        foreach(var m in new[]{_rollMarker,_pallet1,_pallet2})m.Command=async(id,kind)=>await SendAsync(kind,id);
        _client=new(pipeName);
        _client.SnapshotReceived+=snapshot=>OnUi(()=>{_snapshot=snapshot;Render();});
        _client.ConnectionChanged+=online=>OnUi(()=>{_online=online;if(!online) {CancelPreviews();_rollImage=null;_palletImage=null;_palletSide2Image=null;_rollPreview.Clear("Нет связи со службой");_palletPreview.Clear("Нет связи со службой");}Render();});
        Shown+=(_,_)=>{_pump=Task.Run(()=>_client.PollAsync(_stop.Token));Render();};
    }
    private void OnUi(Action action) {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke(action);}catch(InvalidOperationException){ }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_product is null||ClientSize.Width<100)return;
        int w=ClientSize.Width,h=ClientSize.Height,margin=17,gap=17;
        float toolbarScale=Math.Min(1,w/1920f);
        int x=17;
        var buttons=new[]{_start,_pause,_productButton,_templates,_journalButton,_settings};
        int[] widths=[130,130,170,170,170,180];
        for(int i=0;i<buttons.Length;i++) {
            int bw=(int)(widths[i]*toolbarScale);buttons[i].SetBounds(x,12,bw,56);x+=bw+12;
            if(i==1)x+=28;
        }
        _rollPlc.SetBounds(w-650,13,215,54);_palletPlc.SetBounds(w-425,13,215,54);_database.SetBounds(w-195,13,180,54);
        int usable=w-2*margin;
        _product.SetBounds(margin,92,usable,70);
        _productCaption.SetBounds(20,8,(int)(usable*.32)-25,23);_productName.SetBounds(20,30,(int)(usable*.32)-25,35);
        for(int i=0;i<3;i++) {
            int px=(int)(usable*(.34+i*.225));
            _productLabels[i].SetBounds(px+16,8,(int)(usable*.21)-20,23);_productValues[i].SetBounds(px+16,30,(int)(usable*.21)-20,35);
        }
        int journalTop=h-196,mainTop=178,mainHeight=Math.Max(580,journalTop-mainTop-16);
        int rollWidth=(int)((usable-gap)*617d/1869);
        _roll.SetBounds(margin,mainTop,rollWidth,mainHeight);
        _pallet.SetBounds(margin+rollWidth+gap,mainTop,usable-rollWidth-gap,mainHeight);
        _rollTitle.SetBounds(16,15,120,42);
        int[] columns=[174,337,491];
        for(int i=0;i<3;i++) {
            int rx=Math.Max(152+i*Math.Max(1,(rollWidth-168)/3),(int)(columns[i]*rollWidth/617d)-17);
            _rollLabels[i].SetBounds(rx,11,Math.Max(1,(int)(132*rollWidth/617d)),23);
            _rollValues[i].SetBounds(rx,33,Math.Max(1,(int)(132*rollWidth/617d)),29);
        }
        _rollMarker.SetBounds(8,mainHeight-158,rollWidth-16,142);
        _rollPreview.SetBounds(16,68,rollWidth-32,mainHeight-242);
        int palWidth=_pallet.Width,leftWidth=(int)(palWidth*434d/1252),rightStart=leftWidth+32,rightWidth=palWidth-rightStart-16;
        _palletTitle.SetBounds(16,15,leftWidth,42);
        for(int i=0;i<3;i++) {
            int px=rightStart+16+i*rightWidth/3;
            _palletLabels[i].SetBounds(px,12,Math.Max(1,rightWidth/3-24),24);
            _palletValues[i].SetBounds(px,37,Math.Max(1,rightWidth/3-24),30);
        }
        int cardHeight=(mainHeight-94)/2;
        _pallet1.SetBounds(16,62,leftWidth,cardHeight);
        _pallet2.SetBounds(16,78+cardHeight,leftWidth,cardHeight);
        _palletPreview.SetBounds(rightStart,74,rightWidth,mainHeight-90);
        _journal.SetBounds(margin,journalTop,usable,180);
        _journalTitle.SetBounds(15,12,250,40);
        _events.SetBounds(usable-510,6,168,48);_printHistory.SetBounds(usable-330,6,314,48);
        _grid.SetBounds(1,60,usable-2,119);
    }
    private void Render() {
        var s=_snapshot;
        Text="PackLabelling — маркировка продукции"+(s?.Simulation==true?" · ИМИТАЦИЯ":"")+(!_online?" · Нет связи со службой":"");
        _start.Enabled=_online&&!_sending&&s is {Running:false,DatabaseConnected:true}&&s.Plcs.All(p=>p.CanCommand)&&!s.Markers.Any(m=>m.Busy||m.CanApply||m.Error is not null);
        _pause.Enabled=_online&&!_sending&&s?.Running==true;
        _productButton.Enabled=_online&&!_sending&&s is {Running:false}&&!s.Markers.Any(m=>m.Busy||m.CanApply);
        _start.BackColor=s?.Running==true?Theme.Blue:Color.White;_start.ForeColor=s?.Running==true?Color.White:Theme.Ink;
        _templates.Enabled=s is not null;_settings.Enabled=s is not null;_journalButton.Enabled=s is not null;
        if(s is null){foreach(var m in new[]{_rollMarker,_pallet1,_pallet2})m.Enabled=false;return;}
        _productName.Text=s.Product.Name;_productValues[0].Text=s.Product.Code;_productValues[1].Text=s.Product.Batch;_productValues[2].Text=s.Product.BatchDate.ToString("dd.MM.yyyy");
        _rollValues[0].Text=s.Roll?.Number??"—";_rollValues[1].Text=s.Roll is null?"—":$"{s.Roll.LengthMetres:0.###} м";
        _palletValues[0].Text=s.Pallet?.Number??"—";_palletValues[1].Text=s.Pallet is null?"—":$"{s.Pallet.RollCount} рулона";
        RefreshPreview(MarkerId.Roll,s.Roll,_rollPreview);
        RefreshPreview(MarkerId.PalletSide1,s.Pallet,_palletPreview);
        RefreshPreview(MarkerId.PalletSide2,s.Pallet,_palletSide2Cache);
        RenderPlc(_rollPlc,"ПЛК рулонов",s.Plcs.Single(p=>p.Role==PlcRole.RollLine));
        RenderPlc(_palletPlc,"ПЛК поддонов",s.Plcs.Single(p=>p.Role==PlcRole.PalletLine));
        var sync=s.Databases;
        _database.Text=s.Simulation?"Базы: имитация":$"PostgreSQL: {(s.DatabaseConnected?"готова":"не готова")}\nMS SQL: {(sync?.RemoteConnected==true?"связь":"автономно")} · {sync?.PendingRecords??0}";
        _database.ForeColor=!_online||!s.DatabaseConnected?Theme.Red:sync?.RemoteConnected==true||s.Simulation?Theme.Green:Color.DarkOrange;
        foreach(var m in new[]{_rollMarker,_pallet1,_pallet2})m.Enabled=true;
        bool manual=_online&&!_sending&&!s.Running&&s.DatabaseConnected;
        _rollMarker.SetView(s.Markers.Single(m=>m.Id==MarkerId.Roll),manual&&s.Plcs.Any(p=>p.Role==PlcRole.RollApplicator&&p.CanCommand),s.Roll is not null);
        _pallet1.SetView(s.Markers.Single(m=>m.Id==MarkerId.PalletSide1),manual&&s.Plcs.Any(p=>p.Role==PlcRole.PalletSide1Applicator&&p.CanCommand),s.Pallet is not null);
        _pallet2.SetView(s.Markers.Single(m=>m.Id==MarkerId.PalletSide2),manual&&s.Plcs.Any(p=>p.Role==PlcRole.PalletSide2Applicator&&p.CanCommand),s.Pallet is not null);
        UpdateJournal(false);
    }
    private static string PreviewKey(UnitData unit) {
        // JSON includes immutable LabelFields and all job-bound product fields.
        return System.Text.Json.JsonSerializer.Serialize(unit,WireJson.Options);
    }
    private void CancelPreviews() {
        foreach(var stop in _previewStops.Values){stop.Cancel();stop.Dispose();}
        _previewStops.Clear();_previewKeys.Clear();
    }
    private void RefreshPreview(MarkerId marker,UnitData? unit,LabelPreview control) {
        if(!_online){control.Clear("Нет связи со службой");return;}
        string key=unit is null?"":PreviewKey(unit);
        if(_previewKeys.TryGetValue(marker,out var previous)&&previous==key)return;
        _previewKeys[marker]=key;
        if(marker==MarkerId.Roll)_rollImage=null;else if(marker==MarkerId.PalletSide1)_palletImage=null;else _palletSide2Image=null;
        if(_previewStops.Remove(marker,out var old)){old.Cancel();old.Dispose();}
        if(unit is null || !_online){control.Clear(unit is null?"Нет данных изделия":"Нет связи со службой");return;}
        control.Clear("Формирование MXL...");
        var stop=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _previewStops[marker]=stop;
        _=LoadPreviewAsync(marker,key,control,stop.Token);
    }
    private async Task LoadPreviewAsync(MarkerId marker,string key,LabelPreview control,CancellationToken ct) {
        try {
            var reply=await _client.SendPreviewAsync(marker,ct);
            if(ct.IsCancellationRequested)return;
            OnUi(()=>{
                if(ct.IsCancellationRequested||!_online||!_previewKeys.TryGetValue(marker,out var current)||current!=key)return;
                if(!reply.Accepted||reply.Preview is null){control.Clear(reply.Message.Length==0?"Предпросмотр недоступен":reply.Message);return;}
                try {
                    if(reply.Preview.Marker!=marker || reply.Preview.UnitNumber!=(marker==MarkerId.Roll?_snapshot?.Roll?.Number:_snapshot?.Pallet?.Number))
                        throw new InvalidDataException("Изменились данные предпросмотра.");
                    control.ShowPreview(reply.Preview);
                    if(marker==MarkerId.Roll)_rollImage=reply.Preview;else if(marker==MarkerId.PalletSide1)_palletImage=reply.Preview;else _palletSide2Image=reply.Preview;
                } catch(Exception ex){control.Clear("Ошибка PNG: "+ex.Message);}
            });
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(Exception ex) {
            OnUi(()=>{if(_online&&_previewKeys.TryGetValue(marker,out var current)&&current==key)
                control.Clear("Предпросмотр недоступен: "+(ex is TimeoutException or IOException?"нет ответа службы":ex.Message));});
        }
    }
    private void RenderPlc(Label label,string title,PlcView plc) {
        label.Text="● "+title+"\n"+(_online?DisplayNames.Execution(plc.Execution):"Нет связи со службой");
        label.ForeColor=!_online||!plc.Connected?Theme.Red:plc.CanCommand?Theme.Green:
            plc.Execution==PlcExecutionState.AwaitingHeartbeat?Color.DarkOrange:Theme.Red;
    }
    private void UpdateJournal(bool force) {
        if(_snapshot is null)return;
        long latest=_history?HashCode.Combine(_snapshot.History.Length,string.Join(",",_snapshot.History.Select(r=>r.Id.ToString()+r.Stage+r.Synchronized))):_snapshot.Journal.FirstOrDefault()?.Id??0;
        if(!force&&latest==_journalVersion)return;
        _journalVersion=latest;
        _rows=_history?_snapshot.History.Select((r,i)=>new JournalEntry(i,r.Time,DisplayNames.Marker(r.Marker),
            r.UnitNumber+(r.Synchronized is false?" · ожидает синхронизации":""),DisplayNames.Stage(r.Stage))).ToArray():_snapshot.Journal;
        int scroll=Math.Max(0,_grid.FirstDisplayedScrollingRowIndex);
        _grid.RowCount=_rows.Length;
        if(scroll>0&&scroll<_grid.RowCount)_grid.FirstDisplayedScrollingRowIndex=scroll;
        _grid.Invalidate();
        _events.BackColor=_history?Color.White:Theme.BlueFill;_printHistory.BackColor=_history?Theme.BlueFill:Color.White;
    }
    private async Task SendAsync(CommandKind kind,MarkerId? marker=null,string? productCode=null) {
        if(!_online||_sending)return;
        _sending=true;Render();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),kind,marker,productCode),_stop.Token);
            if(!reply.Accepted&&!IsDisposed)TouchDialogs.Message(this,reply.Message,"Команда не принята");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
        catch(Exception){if(!_stop.IsCancellationRequested&&!IsDisposed)TouchDialogs.Message(this,"Связь со службой прервана. Проверьте журнал перед повтором команды.","Нет связи");}
        finally{if(!IsDisposed){_sending=false;Render();}}
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_stop.Cancel();CancelPreviews();_client.Dispose();_palletSide2Cache.Dispose();base.OnFormClosed(e);}
    protected override void Dispose(bool disposing){if(disposing){_stop.Cancel();CancelPreviews();_client.Dispose();}base.Dispose(disposing);}
}
