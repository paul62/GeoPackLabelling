using System.Text.Json;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class MainForm : Form {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop=new();
    private UiSnapshot? _snapshot;
    private bool _online,_sending,_ready,_historyLoading;
    private int _selectedTab;
    private long _journalVersion=-1;
    private JournalEntry[] _rows=[];
    private readonly HashSet<string> _batchPrompts=[];
    private readonly Panel _toolbar=new(){BackColor=Theme.Header},_status=new(){BackColor=Color.FromArgb(197,197,197)};
    private readonly NavigationTab[] _tabs=[new("МАРКИРОВКА"),new("АРТИКУЛЫ"),new("ПРОСМОТР"),new("ИСТОРИЯ"),new("НАСТРОЙКИ"),new("СЕРВИС")];
    private readonly Label _rollPlc=Theme.Label("НЕТ СВЯЗИ",19),_palletPlc=Theme.Label("НЕТ СВЯЗИ",19);
    private readonly BorderPanel _product=new(),_roll=new(),_pallet=new(),_journal=new();
    private readonly Label _productCaption=Theme.Label("ПРОДУКТ",16),_productName=Theme.Value("—");
    private readonly Label[] _productLabels=[Theme.Label("АРТИКУЛ",16),Theme.Label("ПАРТИЯ",16),Theme.Label("ДАТА ПАРТИИ",16)];
    private readonly Label[] _productValues=[Theme.Value("—"),Theme.Value("—"),Theme.Value("—")];
    private readonly Label _rollTitle=Theme.Label("РУЛОН",26),_palletTitle=Theme.Label("ПОДДОН",26),_journalTitle=Theme.Label("ЖУРНАЛ",20);
    private readonly Label[] _rollLabels=[Theme.Label("НОМЕР",16),Theme.Label("ДЛИНА, М",16),Theme.Label("КОПИЙ",16)];
    private readonly Label[] _rollValues=[Theme.Value("—"),Theme.Value("—"),Theme.Value("1")];
    private readonly Label[] _palletLabels=[Theme.Label("НОМЕР",16),Theme.Label("РУЛОНОВ",16),Theme.Label("КОПИЙ",16)];
    private readonly Label[] _palletValues=[Theme.Value("—"),Theme.Value("—"),Theme.Value("2")];
    private readonly MarkingCheckBox _rollDisabled=new(){Name="RollMarkingDisabled",AccessibleName="Рулон: без маркировки"},_palletDisabled=new(){Name="PalletMarkingDisabled",AccessibleName="Поддон: без маркировки, обе стороны"};
    private readonly LabelPreview _rollPreview=new(UnitKind.Roll){Compact=true},_palletPreview=new(UnitKind.Pallet){Compact=true};
    private readonly MarkerControl[] _markers=[new(MarkerId.Roll),new(MarkerId.PalletSide1),new(MarkerId.PalletSide2)];
    private readonly Label[] _statusLabels=Enumerable.Range(0,7).Select(_=>Theme.Label("—",18)).ToArray();
    private readonly DataGridView _grid=new();
    private readonly Button _startMarking=Theme.Button("ПУСК"),_pauseMarking=Theme.Button("ПАУЗА");
    private readonly Panel _rollRecoveryPanel=new(){BackColor=Theme.Widget};
    private readonly Label _rollRecoveryMessage=Theme.Label("",18);
    private readonly Label _rollRecoveryTitle=Theme.Label("НЕУДАЧНОЕ НАКЛЕИВАНИЕ РУЛОННОЙ ЭТИКЕТКИ",19);
    private readonly Button _newQr=Theme.Button("ПЕЧАТЬ ЭТИКЕТКИ С НОВЫМ КОДОМ");
    private readonly Button _manualApplied=Theme.Button("ОТМЕНА — ЭТИКЕТКА НАКЛЕЕНА ВРУЧНУЮ");
    private readonly ToolTip _recoveryHints=new();
    private Guid? _manualConfirmation;
    private readonly Panel _tabSurface=new(){BackColor=Theme.Canvas};
    private readonly ArticlesPanel _articles;
    private readonly DataGridView _historyGrid=new();
    private readonly Label _serviceState=Theme.Label("СЕРВИС · МОНИТОРИНГ ПЛК",24);
    private readonly FlowLayoutPanel _serviceList=new(){AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    private readonly PreviewsPanel _previews;
    private readonly BatchChangePanel _batch;
    private readonly NetworkSettingsPanel _settings;
    private readonly Panel _historyPage=new(){Name="HistoryPage",BackColor=Theme.Canvas},_servicePage=new(){Name="ServicePage",BackColor=Theme.Canvas};
    private readonly Label _historyHeading=Theme.Label("ИСТОРИЯ ПЕЧАТИ",24);
    private readonly Button _historyOpen=Theme.Button("ПРОСМОТР");
    private PrintHistoryRow[] _history=[];
    private readonly Panel _notice=new(){BackColor=Theme.Widget,Visible=false};
    private readonly TextBox _noticeText=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(20),BackColor=Theme.Widget,BorderStyle=BorderStyle.None};
    private readonly Button _dismissNotice=Theme.Button("ПОНЯТНО");
    private readonly System.Windows.Forms.Timer _clock=new(){Interval=1000};
    private bool CanStart=>_online&&!_sending&&_snapshot is {Running:false,DatabaseConnected:true} s&&s.Configuration?.Blocked!=true&&s.Plcs.All(p=>p.CanCommand)&&s.Marking is {RollCanChange:true,PalletCanChange:true}&&(s.BatchChanges?.Length??0)==0&&(s.RollRecoveries?.Length??0)==0&&!s.Markers.Any(m=>m.Busy||m.CanApply||m.Error is not null);
    private bool CanPause=>_online&&!_sending&&_snapshot?.Running==true;

    public MainForm(string pipeName,bool formTest=false) {
        _client=new(pipeName,formTest);
        _batch=new BatchChangePanel(_client,_stop.Token);
        _previews=new PreviewsPanel(_client);
        _articles=new ArticlesPanel(_client,_stop.Token,code=>SendAsync(CommandKind.SelectProduct,productCode:code),()=>_online&&!_sending&&_snapshot is {Running:false}&&_snapshot.Marking is {RollCanChange:true,PalletCanChange:true}&&!_snapshot.Markers.Any(m=>m.Busy||m.CanApply),_batch);
        _settings=new NetworkSettingsPanel(_client,_stop.Token);
        _batch.Dismissed+=()=>PerformLayout();_batch.Confirmed+=()=>SetTab(0);
        Text="PackLabelling — маркировка продукции";
        AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;MinimumSize=new(1600,900);
        StartPosition=FormStartPosition.CenterScreen;WindowState=FormWindowState.Maximized;DoubleBuffered=true;
        Controls.AddRange([_toolbar,_product,_roll,_pallet,_journal,_status,_tabSurface,_notice]);
        _tabSurface.Controls.AddRange([_articles,_previews,_historyPage,_settings,_servicePage]);
        _historyPage.Controls.AddRange([_historyHeading,_historyGrid,_historyOpen]);
        _servicePage.Controls.AddRange([_serviceState,_serviceList]);
        _notice.Controls.AddRange([_noticeText,_dismissNotice]);
        _dismissNotice.Click+=(_,_)=>{_notice.Visible=false;PerformLayout();};
        _historyGrid.ReadOnly=true;_historyGrid.AllowUserToAddRows=false;_historyGrid.RowHeadersVisible=false;
        _historyGrid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_historyGrid.BackgroundColor=Theme.Widget;
        _historyGrid.Name="PrintHistory";_historyGrid.Font=Theme.Font(18);_historyGrid.RowTemplate.Height=44;_historyGrid.ColumnHeadersHeight=48;
        _historyGrid.VirtualMode=true;_historyGrid.AllowUserToDeleteRows=false;_historyGrid.MultiSelect=false;_historyGrid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        foreach(var name in new[]{"Время","Маркиратор","Изделие","Этап","Синхронизация","Задание"})_historyGrid.Columns.Add(name,name);
        _historyGrid.CellValueNeeded+=(_,e)=>{if(e.RowIndex>=_history.Length)return;var row=_history[e.RowIndex];
            e.Value=e.ColumnIndex switch {0=>row.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"),1=>DisplayNames.Marker(row.Marker),2=>row.UnitNumber,3=>DisplayNames.Stage(row.Stage),4=>row.Synchronized switch{true=>"Передано",false=>"Ожидает",_=>"—"},5=>row.Id.ToString(),_=>""};};
        _historyGrid.SelectionChanged+=(_,_)=>UpdateHistoryButton();
        _historyOpen.Click+=async(_,_)=>await OpenHistoryPreviewAsync();
        _historyGrid.CellDoubleClick+=async(_,e)=>{if(e.RowIndex>=0)await OpenHistoryPreviewAsync();};
        _toolbar.Controls.AddRange([.._tabs,_rollPlc,_palletPlc]);
        foreach(var label in new[]{_rollPlc,_palletPlc})label.ForeColor=Color.White;
        _product.Controls.AddRange([_productCaption,_productName,.._productLabels,.._productValues]);
        _roll.Controls.AddRange([_rollTitle,.._rollLabels,.._rollValues,_rollPreview,_rollDisabled,_markers[0]]);
        _pallet.Controls.AddRange([_palletTitle,.._palletLabels,.._palletValues,_palletPreview,_palletDisabled,_markers[1],_markers[2]]);
        _journal.Controls.AddRange([_journalTitle,_grid,_startMarking,_pauseMarking,_rollRecoveryPanel]);_status.Controls.AddRange(_statusLabels);
        _startMarking.Click+=async(_,_)=>await SendAsync(CommandKind.Start);
        _pauseMarking.Click+=async(_,_)=>await SendAsync(CommandKind.Pause);
        _rollRecoveryPanel.Controls.AddRange([_rollRecoveryTitle,_rollRecoveryMessage,_newQr,_manualApplied]);
        _newQr.Enabled=false;_rollRecoveryPanel.Visible=false;
        _recoveryHints.SetToolTip(_newQr,"Ожидается согласованный алгоритм генерации нового уникального QR. Повтор прежнего кода запрещён.");
        _recoveryHints.SetToolTip(_manualApplied,"Только после фактического ручного наклеивания напечатанной этикетки.");
        _manualApplied.Click+=async(_,_)=>{
            var recovery=_snapshot?.RollRecoveries?.FirstOrDefault();
            if(recovery is null)return;
            if(_manualConfirmation!=recovery.JobId){_manualConfirmation=recovery.JobId;Render();return;}
            _manualConfirmation=null;
            await SendAsync(CommandKind.ConfirmManualRollApplied,jobId:recovery.JobId);
        };
        _grid.ReadOnly=true;_grid.VirtualMode=true;_grid.AllowUserToAddRows=false;_grid.AllowUserToDeleteRows=false;
        _grid.RowHeadersVisible=false;_grid.BackgroundColor=Theme.Widget;_grid.BorderStyle=BorderStyle.None;_grid.GridColor=Theme.Edge;
        _grid.Font=Theme.Font(18);_grid.DefaultCellStyle.BackColor=Theme.Widget;_grid.DefaultCellStyle.ForeColor=Theme.Ink;
        _grid.RowTemplate.Height=28;_grid.DefaultCellStyle.Padding=new(6,0,6,0);_grid.ColumnHeadersVisible=false;
        _grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;_grid.MultiSelect=false;
        foreach(var caption in new[]{"Время","Зона","Событие","Состояние"})_grid.Columns.Add(caption,caption);
        _grid.Columns[0].Width=174;_grid.Columns[1].Width=204;_grid.Columns[2].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;_grid.Columns[3].Width=170;
        _grid.CellValueNeeded+=(_,e)=>{if(e.RowIndex>=_rows.Length)return;var r=_rows[e.RowIndex];
            e.Value=e.ColumnIndex switch{0=>r.Time.ToLocalTime().ToString("HH:mm:ss"),1=>r.Zone,2=>r.Message,3=>r.State,_=>""};};
        for(int i=0;i<_tabs.Length;i++){int index=i;_tabs[i].Click+=async(_,_)=>await OpenTabAsync(index);}
        _rollDisabled.Click+=async(_,_)=>await SendAsync(CommandKind.SetMarking,unitKind:UnitKind.Roll,enabled:_rollDisabled.Checked);
        _palletDisabled.Click+=async(_,_)=>await SendAsync(CommandKind.SetMarking,unitKind:UnitKind.Pallet,enabled:_palletDisabled.Checked);
        foreach(var marker in _markers)marker.Command=async(id,kind)=>await SendAsync(kind,id);
        foreach(var preview in new[]{_rollPreview,_palletPreview})preview.Click+=(_,_)=>{if(preview.Preview is {} image)ShowImage(image);};
        _client.SnapshotReceived+=snapshot=>OnUi(()=>{_snapshot=snapshot;Render();});
        _client.ConnectionChanged+=online=>OnUi(()=>{_online=online;Render();});
        _client.PreviewReceived+=()=>OnUi(Render);
        _clock.Tick+=(_,_)=>_statusLabels[6].Text=DateTime.Now.ToString("dd.MM.yyyy  HH:mm:ss");
        Shown+=(_,_)=>{_ = Task.Run(()=>_client.PollAsync(_stop.Token));_clock.Start();Render();};
        foreach(var label in new[]{_rollTitle,_palletTitle}.Concat(_rollLabels).Concat(_palletLabels))label.TextAlign=ContentAlignment.MiddleCenter;
        _ready=true;SetTab(0);PerformLayout();
    }
    private void SetTab(int selected) {
        _selectedTab=selected;
        foreach(var control in new Control[]{_product,_roll,_pallet,_journal})control.Visible=selected==0;
        _tabSurface.Visible=selected!=0;
        var pages=new Control[]{_articles,_previews,_historyPage,_settings,_servicePage};
        for(int i=0;i<pages.Length;i++)pages[i].Visible=selected==i+1;
        for(int i=0;i<_tabs.Length;i++)_tabs[i].Selected=i==selected;
        if(_ready)PerformLayout();
    }
    private async Task OpenTabAsync(int index) {
        SetTab(index);
        if(index==1)await _articles.RefreshAsync();
        if(index==4)await _settings.ActivateAsync();
        if(index==5&&_snapshot is {} snapshot)UpdateService(snapshot);
    }
    private void ShowImage(LabelPreviewImage image){_previews.ShowImage(image);SetTab(2);}
    private void ShowNotice(string message){_noticeText.Text=message;_notice.Visible=true;_notice.BringToFront();PerformLayout();}
    private void UpdateHistoryButton()=>_historyOpen.Enabled=_online&&!_historyLoading&&_historyGrid.CurrentCell is {} cell&&cell.RowIndex<_history.Length;
    private async Task OpenHistoryPreviewAsync() {
        if(_historyLoading||!_online||_historyGrid.CurrentCell is not {} cell||cell.RowIndex>=_history.Length)return;
        var row=_history[cell.RowIndex];_historyLoading=true;UpdateHistoryButton();
        try {var image=await _client.GetPreviewAsync(row.Id,_stop.Token);if(!IsDisposed)ShowImage(image);}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){if(!IsDisposed)ShowNotice(ex.Message);}
        finally{if(!IsDisposed){_historyLoading=false;UpdateHistoryButton();}}
    }
    private void OnUi(Action action) {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke(action);}catch(InvalidOperationException){ }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(!_ready)return;
        const int gap=6,margin=9;int w=ClientSize.Width,h=ClientSize.Height;
        int column=Math.Max(1,(w-2*margin-2*gap)/3),usable=column*3+2*gap;
        _toolbar.SetBounds(0,0,w,80);
        int[] tabWidths=[230,165,165,165,165,165];int tx=margin;
        for(int i=0;i<_tabs.Length;i++){bool active=i==_selectedTab;_tabs[i].SetBounds(tx,active?16:22,tabWidths[i],active?64:58);tx+=tabWidths[i]+8;}
        _rollPlc.SetBounds(w-465,6,228,68);_palletPlc.SetBounds(w-231,6,222,68);
        _product.SetBounds(margin,86,usable,74);
        int nameWidth=Math.Max(200,usable-822);
        int[] px=[6,6+190+gap+nameWidth+gap,6+190+gap+nameWidth+gap+250+gap];int[] pw=[190,250,Math.Max(1,usable-(px[2]+6))];
        for(int i=0;i<3;i++){_productLabels[i].SetBounds(px[i]+6,4,pw[i]-6,24);_productValues[i].SetBounds(px[i],28,pw[i],40);}
        _productCaption.SetBounds(208,4,nameWidth-6,24);_productName.SetBounds(202,28,nameWidth,40);
        int statusTop=h-40,journalTop=statusTop-gap-130;
        int mainTop=166,mainHeight=Math.Max(350,journalTop-gap-mainTop);
        int markerWidth=(usable-6*gap)/3,rollWidth=markerWidth+2*gap;
        _roll.SetBounds(margin,mainTop,rollWidth,mainHeight);_pallet.SetBounds(margin+rollWidth+gap,mainTop,usable-rollWidth-gap,mainHeight);
        const int inset=12,dataWidth=124,markerHeight=134;
        int markerTop=mainHeight-gap-markerHeight,previewLeft=inset+dataWidth+inset;
        int rw=Math.Min(474,_roll.Width-previewLeft-inset),rh=(int)Math.Round(rw*.75);
        int ph=Math.Min(492,markerTop-inset-gap),pwPreview=(int)Math.Round(ph*1.5);
        _rollPreview.SetBounds(previewLeft,inset,rw,rh);
        _palletPreview.SetBounds(previewLeft,inset,pwPreview,ph);
        foreach(var pair in new[]{(_rollTitle,_rollLabels,_rollValues),(_palletTitle,_palletLabels,_palletValues)}) {
            pair.Item1.SetBounds(inset-8,inset,dataWidth+16,36);
            for(int i=0;i<3;i++) {
                pair.Item2[i].SetBounds(inset,50+i*70,dataWidth,20);
                pair.Item3[i].SetBounds(inset,72+i*70,dataWidth,42);
            }
        }
        _rollDisabled.SetBounds(inset,266,dataWidth,76);_palletDisabled.SetBounds(inset,266,dataWidth,76);
        _markers[0].SetBounds(gap,markerTop,markerWidth,markerHeight);
        _markers[1].SetBounds(gap,markerTop,markerWidth,markerHeight);
        _markers[2].SetBounds(_pallet.Width-gap-markerWidth,markerTop,markerWidth,markerHeight);
        _journal.SetBounds(margin,journalTop,usable,130);
        _journalTitle.SetBounds(inset,10,usable-2*inset,24);_grid.SetBounds(inset,40,Math.Max(1,usable-2*inset-354),84);
        _startMarking.SetBounds(Math.Max(8,usable-344),50,160,56);
        _pauseMarking.SetBounds(Math.Max(8,usable-176),50,160,56);
        _rollRecoveryPanel.SetBounds(0,0,usable,130);
        _rollRecoveryTitle.SetBounds(12,4,Math.Max(1,usable-24),27);
        _rollRecoveryMessage.SetBounds(12,30,Math.Max(1,usable-24),27);
        int actionWidth=Math.Max(150,(usable-36)/2);
        _newQr.SetBounds(12,64,actionWidth,56);
        _manualApplied.SetBounds(24+actionWidth,64,actionWidth,56);
        _status.SetBounds(0,statusTop,w,40);
        int noticeHeight=_notice.Visible&&_selectedTab!=0?142:0;
        _tabSurface.SetBounds(margin,86,usable,Math.Max(1,statusTop-92-noticeHeight));
        var page=_tabSurface.ClientRectangle;
        foreach(var view in new Control[]{_articles,_previews,_historyPage,_settings,_servicePage})view.SetBounds(0,0,page.Width,page.Height);
        _historyHeading.SetBounds(12,8,Math.Max(1,page.Width-292),48);_historyOpen.SetBounds(page.Width-268,8,256,56);
        _historyGrid.SetBounds(12,76,Math.Max(1,page.Width-24),Math.Max(1,page.Height-88));
        _serviceState.SetBounds(20,12,Math.Max(1,page.Width-40),48);
        _serviceList.SetBounds(20,70,Math.Max(1,page.Width-40),Math.Max(1,page.Height-90));
        if(_notice.Visible){_notice.SetBounds(margin,_selectedTab==0?journalTop:statusTop-136,usable,130);_noticeText.SetBounds(12,10,Math.Max(1,usable-268),108);_dismissNotice.SetBounds(usable-244,62,228,56);}
        int[] stops=[9,244,440,680,900,1140,1494,1911];
        for(int i=0;i<7;i++){int x=stops[i]*w/1920;int right=stops[i+1]*w/1920;_statusLabels[i].SetBounds(x+gap,0,Math.Max(1,right-x-2*gap),40);}
    }
    private void Render() {
        var s=_snapshot;Text=_client.IsFormTest?"PackLabelling — ТЕСТ ФОРМЫ · без оборудования и БД":(s?.Configuration?.LineNumber>0?$"PackLabelling — линия № {s.Configuration.LineNumber}":"PackLabelling — маркировка продукции")+
            (s?.Simulation==true?" · ИМИТАЦИЯ":"")+(!_online?" · Нет связи со службой":"");
        _tabs[0].Enabled=!_sending;_tabs[1].Enabled=_online&&s is not null;
        _tabs[2].Enabled=_online&&s is not null;_tabs[3].Enabled=_online&&s is not null;_tabs[4].Enabled=_online&&!_sending;_tabs[5].Enabled=_online&&s is not null;
        _articles.RefreshPermissions();_batch.Observe(s,_online);_previews.UpdateSnapshot(s,_online);UpdateHistoryButton();
        _startMarking.Enabled=CanStart;_pauseMarking.Enabled=CanPause;
        var pending=s?.RollRecoveries?.FirstOrDefault();
        if(pending is null || s?.RollRecoveries?.Length!=1)_manualConfirmation=null;
        else if(_manualConfirmation.HasValue && _manualConfirmation!=pending.JobId)_manualConfirmation=null;
        _rollRecoveryPanel.Visible=_selectedTab==0&&pending is not null;
        if(pending is not null) {
            string qr=string.IsNullOrWhiteSpace(pending.QrCode)?"без QR":pending.QrCode;
            string shownQr=qr.Length>75?qr[..75]+"…":qr;
            _rollRecoveryMessage.Text=s!.RollRecoveries!.Length>1?
                "Несколько незавершённых рулонных заданий — ручное подтверждение заблокировано.":
                $"Изделие {pending.UnitNumber} · артикул {pending.ProductCode} · QR: {shownQr}";
            _recoveryHints.SetToolTip(_rollRecoveryMessage,qr);
            _manualApplied.Text=_manualConfirmation==pending.JobId?"ПОДТВЕРДИТЬ РУЧНОЕ НАКЛЕИВАНИЕ":
                "ОТМЕНА — ЭТИКЕТКА НАКЛЕЕНА ВРУЧНУЮ";
            _manualApplied.Enabled=_online&&!_sending&&s?.Running==false&&s.DatabaseConnected&&s.RollRecoveries.Length==1&&s.Configuration?.Blocked!=true&&
                s.Markers.All(m=>!m.Busy&&!m.CanApply)&&s.Marking?.RollAutomaticBusy!=true&&
                s.Plcs.Any(p=>p.Role==PlcRole.RollApplicator&&p.CanCommand);
        }
        _statusLabels[0].Text=_client.IsFormTest?"● ТЕСТ ФОРМЫ":"● Служба: "+(_online?"на связи":"нет связи");_statusLabels[0].ForeColor=_online?Theme.Green:Theme.Red;
        _statusLabels[1].Text="Режим: "+(!_online?"НЕИЗВЕСТЕН":s?.Running==true?"РАБОТА":"ПАУЗА");
        _statusLabels[2].Text=s?.Simulation==true?"Express: имитация":"Express: "+(_online&&s?.DatabaseConnected==true?"готова":"не готова");
        _statusLabels[2].ForeColor=_online&&s?.DatabaseConnected==true?Theme.Green:Theme.Red;
        _statusLabels[3].Text=s?.Simulation==true?"MS SQL: имитация":"MS SQL: "+(_online&&s?.Databases?.RemoteConnected==true?"на связи":"автономно");
        _statusLabels[3].ForeColor=s?.Simulation==true?Theme.Muted:_online&&s?.Databases?.RemoteConnected==true?Theme.Green:Color.DarkOrange;
        _statusLabels[4].Text="К синхронизации: "+(s?.Databases?.PendingRecords.ToString()??"—");
        _statusLabels[5].Text=s?.Simulation==true?"Синхронизация: имитация":s?.Databases?.Error is not null?"Синхронизация: ошибка":s?.Databases?.RemoteConnected!=true?"Синхронизация: ожидание":s.Databases.PendingRecords>0?"Синхронизация: передача":"Синхронизация: завершена";
        _statusLabels[5].ForeColor=s?.Simulation!=true&&s?.Databases?.Error is not null?Theme.Red:Theme.Ink;
        _statusLabels[6].Text=DateTime.Now.ToString("dd.MM.yyyy  HH:mm:ss");
        _rollDisabled.Checked=s?.Marking?.RollEnabled==false;_palletDisabled.Checked=s?.Marking?.PalletEnabled==false;
        _rollDisabled.Enabled=_online&&!_sending&&s?.Marking?.RollCanChange==true;
        _palletDisabled.Enabled=_online&&!_sending&&s?.Marking?.PalletCanChange==true;
        foreach(var marker in _markers) {
            var id=Array.IndexOf(_markers,marker) switch{0=>MarkerId.Roll,1=>MarkerId.PalletSide1,_=>MarkerId.PalletSide2};
            var role=id switch{MarkerId.Roll=>PlcRole.RollApplicator,MarkerId.PalletSide1=>PlcRole.PalletSide1Applicator,_=>PlcRole.PalletSide2Applicator};
            marker.SetView(s?.Markers.Single(m=>m.Id==id),_online&&!_sending&&s is {Running:false,DatabaseConnected:true}&&s.Configuration?.Blocked!=true&&
                !(id==MarkerId.Roll?s.Marking?.RollAutomaticBusy==true:s.Marking?.PalletAutomaticBusy==true),id==MarkerId.Roll?s?.Roll is not null:s?.Pallet is not null,
                _online,s?.Plcs.Any(p=>p.Role==role&&p.CanCommand)==true,id==MarkerId.Roll?s?.Marking?.RollEnabled!=false:s?.Marking?.PalletEnabled!=false,
                s?.BatchChanges?.Any(c=>c.Kind==(id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))!=true);
        }
        RenderPlc(_rollPlc,"ПЛК УПАКОВКИ",s?.Plcs.Single(p=>p.Role==PlcRole.RollLine));
        RenderPlc(_palletPlc,"ПЛК ПАЛЛЕТАЙЗЕРА",s?.Plcs.Single(p=>p.Role==PlcRole.PalletLine));
        if(s is null)return;
        if(s.Configuration?.RestartRequired==true)_statusLabels[1].Text="Перезапуск";
        _productCaption.Text=s.Article is {} article?$"ПРОДУКТ · {(article.Offline?"ЛОКАЛЬНО":"ERP")} · {article.CachedUtc.ToLocalTime():dd.MM HH:mm}":"ПРОДУКТ";
        _productName.Text=s.Product.Name;_productValues[0].Text=s.Product.Code;_productValues[1].Text=s.Product.Batch;_productValues[2].Text=s.Product.BatchDate.ToString("dd.MM.yyyy");
        _rollValues[0].Text=s.Roll?.Number??"—";_rollValues[1].Text=s.Roll is null||s.Roll.LengthMetres<=0?"—":$"{s.Roll.LengthMetres:0.###}";
        _palletValues[0].Text=s.Pallet?.Number??"—";_palletValues[1].Text=s.Pallet is null||s.Pallet.RollCount<=0?"—":s.Pallet.RollCount.ToString();
        RenderPreview(_rollPreview,s,MarkerId.Roll,s.Roll);
        var side=(s.Previews??[]).Any(p=>p.Marker==MarkerId.PalletSide1)?MarkerId.PalletSide1:MarkerId.PalletSide2;
        RenderPreview(_palletPreview,s,side,s.Pallet);
        UpdateJournal();UpdateService(s);
        if(!_history.SequenceEqual(s.History)) {
            Guid? selected=_historyGrid.CurrentCell is {} old&&old.RowIndex<_history.Length?_history[old.RowIndex].Id:null;
            _history=s.History;_historyGrid.RowCount=_history.Length;_historyGrid.Invalidate();
            int index=selected is {} id?Array.FindIndex(_history,x=>x.Id==id):-1;
            if(index>=0)_historyGrid.CurrentCell=_historyGrid[0,index];UpdateHistoryButton();
        }
        if(_batch.Request is null && !_sending && Enabled)foreach(var change in s.BatchChanges??[]) {
            string key=$"{change.LineId}/{change.RequestSequence}/{change.LineProductCode}/{change.SelectedProductCode}";
            if(!_batchPrompts.Add(key))continue;
            if(_batchPrompts.Count>200)_batchPrompts.Clear();
            BeginInvoke(()=>{if(!IsDisposed && Enabled && _batch.Request is null && _snapshot?.BatchChanges?.Contains(change)==true){_batch.ShowRequest(change);_ = OpenTabAsync(1);}});
            break;
        }
    }
    private void UpdateService(UiSnapshot s) {
        if(_selectedTab!=5)return;
        _serviceList.SuspendLayout();
        try {
            foreach(Control old in _serviceList.Controls.Cast<Control>().ToArray())old.Dispose();
            _serviceList.Controls.Clear();
            foreach(var plc in s.Plcs) {
                var io=s.ServiceIo?.FirstOrDefault(x=>x.PlcId==plc.Id);
                string status=!_online||!plc.Connected||plc.Execution is PlcExecutionState.NoConnection or PlcExecutionState.HeartbeatLost
                    ?"НЕТ СВЯЗИ":plc.CanCommand?"РАБОТА":"ОСТАНОВ";
                var group=new Panel{Width=Math.Max(500,_serviceList.ClientSize.Width-28),Height=74+38*(io?.Inputs.Length??0)+60*(io?.Outputs.Length??0),BackColor=Theme.Widget,Margin=new Padding(3,3,3,12)};
                var header=Theme.Label(plc.Id+"  "+status,22);
                header.ForeColor=status=="РАБОТА"?Theme.Green:status=="ОСТАНОВ"?Color.Orange:Theme.Red;
                header.SetBounds(12,4,group.Width-24,40);group.Controls.Add(header);
                var service=Theme.Label("Сервисный режим ПЛК: "+(io?.ServiceModeActive==true?"ВКЛ":"ВЫКЛ"),17);
                service.SetBounds(12,42,group.Width-24,28);group.Controls.Add(service);
                int y=74;
                foreach(var input in io?.Inputs??[]) {
                    var line=Theme.Label("ВХОД  "+input.Name+"     "+(input.Active?"ВКЛ":"ВЫКЛ"),18);
                    line.ForeColor=input.Active?Theme.Green:Theme.Ink;
                    line.SetBounds(18,y,group.Width-36,34);group.Controls.Add(line);y+=38;
                }
                foreach(var output in io?.Outputs??[]) {
                    string name=output.Name,id=plc.Id;
                    bool desired=!output.Active;
                    var line=Theme.Label("ВЫХОД  "+name+"     "+(output.Active?"ВКЛ":"ВЫКЛ"),18);
                    line.ForeColor=output.Active?Theme.Green:Theme.Ink;
                    line.SetBounds(18,y,group.Width-260,50);group.Controls.Add(line);
                    var button=Theme.Button(desired?"ВКЛЮЧИТЬ":"ВЫКЛЮЧИТЬ");
                    button.SetBounds(group.Width-230,y,208,48);
                    button.Enabled=_online&&!_sending&&!s.Running&&plc.CanCommand&&io?.ServiceModeActive==true&&
                        s.Markers.All(m=>!m.Busy&&!m.CanApply)&&
                        s.Marking?.RollAutomaticBusy!=true&&s.Marking?.PalletAutomaticBusy!=true&&s.Configuration?.Blocked!=true;
                    button.Click+=async(_,_)=>await SendAsync(CommandKind.SetServiceOutput,plcId:id,outputName:name,outputState:desired);
                    group.Controls.Add(button);y+=60;
                }
                _serviceList.Controls.Add(group);
            }
        } finally {_serviceList.ResumeLayout();}
    }
    private void RenderPreview(LabelPreview control,UiSnapshot snapshot,MarkerId marker,UnitData? unit) {
        var info=(snapshot.Previews??[]).SingleOrDefault(p=>p.Marker==marker);
        if(!_online||unit is null||info is null||info.UnitSha256!=LabelIdentity.UnitHash(unit)){control.ShowPreview(null);return;}
        var image=_client.CachedPreview(info.JobId);control.ShowPreview(image,image is null?"Загрузка сохранённого отпечатка…":null);
    }
    private void RenderPlc(Label label,string title,PlcView? plc) {
        label.Text=!_online||plc?.Connected!=true||plc.Execution is PlcExecutionState.NoConnection or PlcExecutionState.HeartbeatLost?"НЕТ СВЯЗИ":plc.CanCommand?"РАБОТА":"ОСТАНОВ";
        label.ForeColor=label.Text=="НЕТ СВЯЗИ"?Theme.Red:label.Text=="РАБОТА"?Theme.Green:Color.Orange;
    }
    private void UpdateJournal() {
        if(_snapshot is null)return;long latest=_snapshot.Journal.FirstOrDefault()?.Id??0;if(latest==_journalVersion)return;
        _journalVersion=latest;_rows=_snapshot.Journal;int scroll=Math.Max(0,_grid.FirstDisplayedScrollingRowIndex);_grid.RowCount=_rows.Length;
        if(scroll>0&&scroll<_grid.RowCount)_grid.FirstDisplayedScrollingRowIndex=scroll;_grid.Invalidate();

    }
    private async Task SendAsync(CommandKind kind,MarkerId? marker=null,string? productCode=null,UnitKind? unitKind=null,bool? enabled=null,string? plcId=null,string? outputName=null,bool? outputState=null,Guid? jobId=null) {
        if(!_online||_sending)return;_sending=true;Render();
        try {var reply=await _client.SendAsync(new(Guid.NewGuid(),kind,marker,productCode,UnitKind:unitKind,Enabled:enabled,PlcId:plcId,OutputName:outputName,OutputState:outputState,JobId:jobId),_stop.Token);
            if(!reply.Accepted&&!IsDisposed)ShowNotice(reply.Message);}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
        catch(Exception){if(!_stop.IsCancellationRequested&&!IsDisposed)ShowNotice("Связь со службой прервана. Проверьте журнал перед повтором команды.");}
        finally{if(!IsDisposed){_sending=false;Render();}}
    }
    // Render the actual child controls at their layout bounds. A CI desktop can clamp a top-level
    // native window even when its requested client layout is larger than the monitor.
    internal Bitmap RenderLayout() {
        PerformLayout();
        var bitmap=new Bitmap(ClientSize.Width,ClientSize.Height);
        try {
            using var graphics=Graphics.FromImage(bitmap);graphics.Clear(BackColor);
            foreach(Control control in Controls) {
                if(!control.Visible||control.Width<1||control.Height<1)continue;
                using var part=new Bitmap(control.Width,control.Height);
                control.DrawToBitmap(part,new Rectangle(Point.Empty,control.Size));
                graphics.DrawImageUnscaled(part,control.Location);
            }
            return bitmap;
        } catch {bitmap.Dispose();throw;}
    }
    internal string CheckLayout() {
        PerformLayout();foreach(var marker in _markers)marker.CheckLayout();
        if(_markers.Any(m=>m.Size!=_markers[0].Size)||_markers[0].Parent!=_roll||_markers[1].Parent!=_pallet||_markers[2].Parent!=_pallet)
            throw new InvalidOperationException("Identical marker cards must belong to their roll/pallet containers.");
        foreach(var marker in _markers)if(!marker.Parent!.ClientRectangle.Contains(marker.Bounds)||marker.Parent.Height-marker.Bottom!=6)
            throw new InvalidOperationException("Marker card must fit inside its parent with a 6px bottom inset.");
        if(_markers[0].Top-_rollPreview.Bottom<6||_markers[1].Top-_palletPreview.Bottom<6||Math.Abs(_markers[2].Left-_markers[1].Right-6)>2)
            throw new InvalidOperationException("Nested marker cards overlap a preview or have inconsistent insets.");
        foreach(var pair in new[]{(_roll,_rollPreview,4d/3),(_pallet,_palletPreview,1.5)}) {
            if(!pair.Item1.ClientRectangle.Contains(pair.Item2.Bounds)||pair.Item2.Top!=12||pair.Item2.Left!=148||
                Math.Abs(pair.Item2.Width-pair.Item2.Height*pair.Item3)>2)throw new InvalidOperationException("Preview alignment or aspect differs.");
        }
        foreach(var pair in new[]{(_rollDisabled,_roll,_rollPreview,_markers[0]),(_palletDisabled,_pallet,_palletPreview,_markers[1])}) {
            var box=pair.Item1;
            if(!pair.Item2.ClientRectangle.Contains(box.Bounds)||box.Height<56||box.Width<100||box.Top<254||box.Right>pair.Item3.Left-6||box.Bottom>pair.Item4.Top-6)
                throw new InvalidOperationException("Touch marking checkboxes must fit the data column without overlapping previews or markers.");
        }
        if(_status.Bottom!=ClientSize.Height||_status.Top-_journal.Bottom!=6)
            throw new InvalidOperationException("Status bar placement differs.");
        for(int i=0;i<_tabs.Length;i++) {
            if(_tabs[i].Bottom!=_toolbar.Height||(i>0&&_tabs[i].Left-_tabs[i-1].Right!=8))
                throw new InvalidOperationException("Tabs must join the page with 8px gaps.");
        }
        if(_tabs[^1].Right>_rollPlc.Left-6)throw new InvalidOperationException("Navigation overlaps PLC indicators.");
        foreach(var pair in new[]{(_rollTitle,_rollLabels,_rollValues),(_palletTitle,_palletLabels,_palletValues)}) {
            if(pair.Item1.Left+pair.Item1.Width/2!=pair.Item3[0].Left+pair.Item3[0].Width/2||
                TextRenderer.MeasureText(pair.Item1.Text,pair.Item1.Font).Width>pair.Item1.Width||pair.Item1.TextAlign!=ContentAlignment.MiddleCenter)
                throw new InvalidOperationException("Data column title alignment differs.");
            for(int i=0;i<3;i++)if(pair.Item2[i].TextAlign!=ContentAlignment.MiddleCenter||pair.Item2[i].Left!=12||pair.Item3[i].Left!=12||pair.Item3[i].Width!=124)
                throw new InvalidOperationException("Data fields must be centered in identical vertical columns.");
        }
        if(_roll.BackColor!=_pallet.BackColor||_roll.BackColor!=_journal.BackColor||_markers.Any(m=>m.BackColor.GetBrightness()<=_roll.BackColor.GetBrightness()))
            throw new InvalidOperationException("Widget levels must share colors and marker cards must be lighter.");
        return JsonSerializer.Serialize(new{ClientSize,tabs=_tabs.Select(t=>new{t.Text,t.Bounds,t.Selected}),roll=_rollPreview.Bounds,pallet=_palletPreview.Bounds,markers=_markers.Select(m=>m.LayoutDescription()),markingCheckboxes=new[]{_rollDisabled,_palletDisabled}.Select(c=>new{c.Name,c.Bounds,c.Checked,c.Enabled}),status=_status.Bounds},new JsonSerializerOptions{WriteIndented=true});
    }
    internal async Task CheckTabPagesAsync(string screenshot) {
        int windows=Application.OpenForms.Count;
        try {
            for(int tab=0;tab<_tabs.Length;tab++) {
                await OpenTabAsync(tab);await Task.Delay(100);PerformLayout();
                if(Application.OpenForms.Count!=windows||Controls.Cast<Control>().SelectMany(Descendants).Any(c=>c is Form))
                    throw new InvalidOperationException("A navigation section opened another window.");
                if(_tabs.Count(t=>t.Selected)!=1||!_tabs[tab].Selected)throw new InvalidOperationException("Navigation selected multiple pages.");
                if(tab==4)_settings.CheckLayout();
                using var image=RenderLayout();image.Save(screenshot+".tab-"+tab+".png",System.Drawing.Imaging.ImageFormat.Png);
            }
            await ArticlesPanel.CheckVirtualCatalogAsync();
            if(_client.IsFormTest)FormDemoData.Check();
        } finally {SetTab(0);}
        static IEnumerable<Control> Descendants(Control root) {
            yield return root;foreach(Control child in root.Controls)foreach(var item in Descendants(child))yield return item;
        }
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_recoveryHints.Dispose();_stop.Cancel();_clock.Stop();_client.Dispose();base.OnFormClosed(e);}
    protected override void Dispose(bool disposing){if(disposing){_clock.Dispose();_stop.Cancel();_client.Dispose();}base.Dispose(disposing);}
}







