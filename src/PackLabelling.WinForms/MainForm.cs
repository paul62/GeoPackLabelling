using System.Text.Json;
using System.Diagnostics;
using PackLabelling.Infrastructure;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class MainForm : Form {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop=new();
    private UiSnapshot? _snapshot;
    private long _snapshotRevision=-1;
    private bool _online,_sending,_ready,_historyLoading,_batchChecking;
    private const int ProductionTab=1,ArticlesTab=2,SettingsTab=3,ServiceTab=4;
    private int _selectedTab;
    private long _journalVersion=-1;
    private JournalEntry[] _rows=[];
    private readonly HashSet<BatchChangeRequest> _batchPrompts=[];
    private readonly Panel _toolbar=new(){BackColor=Theme.Header},_status=new(){BackColor=Theme.Widget};
    private readonly NavigationTab[] _tabs=[new("МАРКИРОВКА"),new("ПРОДУКЦИЯ"),new("АРТИКУЛЫ"),new("НАСТРОЙКИ"),new("СЕРВИС")];
    private readonly BorderPanel _lineStatus=new(){Name="LinePlcStatus",AccessibleName="ПЛК линий"};
    private readonly LineStatusCard _rollPlcGroup=new("WinderPlcStatus","ПЛК НАМОТЧИКА"),_palletPlcGroup=new("PalletizerPlcStatus","ПЛК ПАЛЛЕТАЙЗЕРА");
    private readonly CpuIndicators[] _applicatorCpus=[new(),new(),new()];
    private readonly Label[] _applicatorCpuTitles=[
        Theme.Label("ПЛК АППЛИКАТОРА РУЛОНА",13,true),
        Theme.Label("ПЛК АППЛИКАТОРА ПОДДОНА 1",13,true),
        Theme.Label("ПЛК АППЛИКАТОРА ПОДДОНА 2",13,true)];
    private readonly Button _startService=Theme.Button("ЗАПУСТИТЬ СЛУЖБУ");
    private bool _serviceStarting;
    private MarkerId _palletPreviewMarker=MarkerId.PalletSide1;
    private readonly ToolTip _deviceNotes=new();
    private readonly BorderPanel _product=new(),_roll=new(),_pallet=new(),_journal=new();
    private readonly Label _productCaption=Theme.Label("ПРОДУКТ",16),_productName=Theme.Value("—"),
        _eknAlert=Theme.Label("",15);
    private readonly Label[] _productLabels=[Theme.Label("EKN",16),Theme.Label("ПАРТИЯ",16),Theme.Label("ДАТА ПАРТИИ",16)];
    private readonly Label[] _productValues=[Theme.Value("—"),Theme.Value("—"),Theme.Value("—")];
    private readonly Label _rollTitle=Theme.Label("РУЛОН",26),_palletTitle=Theme.Label("ПОДДОН",26),_journalTitle=Theme.Label("ЖУРНАЛ",20);
    private readonly Label[] _rollLabels=[Theme.Label("НОМЕР",16),Theme.Label("ДЛИНА, М",16)];
    private readonly Label[] _rollValues=[Theme.Value("—"),Theme.Value("—")];
    private readonly Label[] _palletLabels=[Theme.Label("НОМЕР",16),Theme.Label("РУЛОНОВ",16)];
    private readonly Label[] _palletValues=[Theme.Value("—"),Theme.Value("—")];
    private readonly MarkingCheckBox _rollDisabled=new(){Name="RollMarkingDisabled",Text="",AccessibleName="Рулон: без маркировки"},_palletSide1Disabled=new(){Name="PalletSide1MarkingDisabled",Text="Стор. 1",AccessibleName="Поддон: сторона 1 без маркировки"},_palletSide2Disabled=new(){Name="PalletSide2MarkingDisabled",Text="Стор. 2",AccessibleName="Поддон: сторона 2 без маркировки"};
    private readonly Label _rollBypassLabel=Theme.Label("Без маркировки",14),_palletBypassLabel=Theme.Label("Без маркировки",14),_palletTemplateLabel=Theme.Label("Локальный макет",14);
    private readonly MarkingCheckBox[] _templateModes=[
        new(){Name="RollManualTemplate",Text="Локальный\nмакет",AccessibleName="Рулон: локальный макет"},
        new(){Name="PalletSide1ManualTemplate",Text="Стор. 1",AccessibleName="Поддон: локальный макет стороны 1"},
        new(){Name="PalletSide2ManualTemplate",Text="Стор. 2",AccessibleName="Поддон: локальный макет стороны 2"}];
    private readonly LabelPreview _rollPreview=new(){AccessibleName="Этикетка рулона"},_palletPreview=new(){AccessibleName="Этикетка поддона"};
    private readonly MarkerControl[] _markers=[new(MarkerId.Roll),new(MarkerId.PalletSide1),new(MarkerId.PalletSide2)];
    private readonly Panel _markerRow=new(){BackColor=Theme.Canvas};
    private readonly Label _syncError=Theme.Label("Ошибка синхронизации с 1С"),_clockDisplay=Theme.Label("");
    private readonly StatusIndicator[] _statusIcons=Enum.GetValues<StatusGlyph>().Select(g=>new StatusIndicator(g)).ToArray();
    private readonly ContextMenuStrip _localDatabaseActions=new();
    private readonly ContextMenuStrip _labelActions=new();
    private readonly DataGridView _grid=new();
    private readonly Panel _rollRecoveryPanel=new(){BackColor=Theme.Widget};
    private readonly Label _rollRecoveryMessage=Theme.Label("",18);
    private readonly Label _rollRecoveryTitle=Theme.Label("НЕУДАЧНОЕ НАНЕСЕНИЕ · РУЛОН",19);
    private readonly Button _retryApplication=Theme.Button("ПОВТОРИТЬ");
    private readonly Button _manualApplied=Theme.Button("НАКЛЕЕНО ВРУЧНУЮ");
    private readonly ToolTip _recoveryHints=new();
    private readonly Panel _tabSurface=new(){BackColor=Theme.Canvas};
    private readonly ArticlesPanel _articles;
    private readonly DataGridView _historyGrid=new();
    private readonly Label _serviceState=Theme.Label("ОБОРУДОВАНИЕ",24);
    private readonly Button _plcExchange=Theme.Button("Обмен с ПЛК");
    private readonly Button _applicatorJournals=Theme.Button("Журналы аппликаторов");
    private PlcExchangeForm? _plcExchangeForm;
    private PlcDbForm? _plcDbForm;
    private readonly Button _plcDb=Theme.Button("ДАННЫЕ DB");
    private readonly Dictionary<MarkerId,(ProductData Product,DateTimeOffset? ArticleRevision,bool Manual,LabelPreviewImage? Image,string? Error)> _selectedTemplates=[];
    private readonly Dictionary<string,string> _operatorProblems=[];
    private ApplicatorJournalForm? _applicatorJournalForm;
    private readonly TableLayoutPanel _serviceList=new(){AutoScroll=false,ColumnCount=3,RowCount=1,GrowStyle=TableLayoutPanelGrowStyle.FixedSize,BackColor=Theme.Canvas};
    private readonly ServiceEquipmentCard[] _serviceCards=[new("ПЛК АППЛИКАТОРА РУЛОНА"),new("ПЛК АППЛИКАТОРА ПОДДОНА 1"),new("ПЛК АППЛИКАТОРА ПОДДОНА 2")];
    private readonly LineSignalsPanel _winderService=new(false),_palletizerService=new(true);
    private PreviewsPanel? _openPreview;
    private bool _openingTemplate;
    private readonly AdministratorSettingsPanel _settings;
    private readonly Panel _historyPage=new(){Name="HistoryPage",BackColor=Theme.Canvas},_servicePage=new(){Name="ServicePage",BackColor=Theme.Canvas};
    private readonly Button _batchView=Theme.Button("ПАРТИИ");
    private readonly BatchesPanel _batches;
    private bool _showBatches;
    private bool _returnToMarkingAfterBatch;
    private readonly Label _historyHeading=Theme.Label("ПРОДУКЦИЯ",24);
    private readonly Button _historyOpen=Theme.Button("ПРОСМОТР");
    private PrintHistoryRow[] _history=[];
    private readonly Queue<(string Message,MessageBoxIcon Icon)> _notices=new();
    private bool _noticeScheduled;
    private readonly System.Windows.Forms.Timer _clock=new(){Interval=50};
    private bool _cpuAlarmDimmed;
    public MainForm(string pipeName,bool formTest=false,bool openSettings=false,bool serviceAction=false,bool startService=false) {
        _client=new(pipeName,formTest);
        _articles=new ArticlesPanel(_client,_stop.Token);
        _settings=new AdministratorSettingsPanel(_client,_stop.Token,()=>_snapshot);
        Text="PackLabelling — маркировка продукции";
        AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;MinimumSize=new(1600,900);
        StartPosition=FormStartPosition.CenterScreen;WindowState=FormWindowState.Maximized;DoubleBuffered=true;
        Controls.AddRange([_toolbar,_product,_roll,_pallet,_lineStatus,_journal,_status,_tabSurface]);
        _tabSurface.Controls.AddRange([_articles,_historyPage,_settings,_servicePage]);
        _batches=new(_client,_stop.Token){Visible=false};
        _batches.BatchCheckRequested+=async()=>{
            if(_snapshot?.BatchChanges?.FirstOrDefault() is {} request)await CheckBatchRequestAsync(request);
        };
        _historyPage.Controls.AddRange([_historyHeading,_historyGrid,_historyOpen,_batchView,_batches]);
        _batchView.Click+=async(_,_)=>{
            ShowBatches(!_showBatches);
            if(_showBatches)await _batches.RefreshAsync();
        };
        _servicePage.Controls.AddRange([_serviceState,_winderService,_palletizerService,_serviceList,_applicatorJournals,_plcExchange,_plcDb,_startService]);
        _startService.Click+=async(_,_)=>await StartServiceAsync(pipeName);
        _applicatorJournals.Click+=(_,_)=>{
            if(_applicatorJournalForm is {IsDisposed:false}){_applicatorJournalForm.Activate();return;}
            _applicatorJournalForm=new(_client);
            _applicatorJournalForm.Show(this);
        };
        _plcExchange.Click+=(_,_)=>{
            if(_plcExchangeForm is {IsDisposed:false}){_plcExchangeForm.Activate();return;}
            _plcExchangeForm=new(_client,_snapshot?.Plcs??[]);
            _plcExchangeForm.Show(this);
        };
        _plcDb.Click+=(_,_)=>{
            if(_plcDbForm is {IsDisposed:false}){_plcDbForm.Activate();return;}
            _plcDbForm=new(_client,_snapshot?.Plcs??[]);_plcDbForm.Show(this);
        };
        _serviceList.RowStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<_serviceCards.Length;i++) {
            _serviceList.ColumnStyles.Add(new(SizeType.Percent,100f/3));
            var card=_serviceCards[i];card.Dock=DockStyle.Fill;card.Margin=new(3);_serviceList.Controls.Add(card,i,0);
            card.OutputRequested=(plc,output,active)=>SendAsync(CommandKind.SetServiceOutput,plcId:plc,outputName:output,outputState:active);
            var marker=(MarkerId)i;
            card.ResetRequested=()=>SendAsync(CommandKind.Reset,marker);
        }
        _historyGrid.ReadOnly=true;_historyGrid.AllowUserToAddRows=false;_historyGrid.RowHeadersVisible=false;
        _historyGrid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_historyGrid.BackgroundColor=Theme.Widget;
        _historyGrid.Name="PrintHistory";_historyGrid.Font=Theme.Font(18);_historyGrid.RowTemplate.Height=44;_historyGrid.ColumnHeadersHeight=48;
        _historyGrid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _historyGrid.VirtualMode=true;_historyGrid.AllowUserToDeleteRows=false;_historyGrid.MultiSelect=false;_historyGrid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        foreach(var name in new[]{"Время","Маркиратор","Изделие"})_historyGrid.Columns.Add(name,name);
        _historyGrid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Applied",HeaderText="Нанесено"});
        _historyGrid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Synchronized",HeaderText="Синхронизация",ThreeState=true});
        _historyGrid.CellValueNeeded+=(_,e)=>{
            if(e.RowIndex<0||e.RowIndex>=_history.Length)return;
            var row=_history[e.RowIndex];
            e.Value=e.ColumnIndex switch {
                0=>row.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"),
                1=>DisplayNames.Marker(row.Marker),
                2=>row.UnitNumber,
                3=>row.Stage==JobStage.Applied,
                4=>row.Synchronized switch{true=>CheckState.Checked,false=>CheckState.Unchecked,_=>CheckState.Indeterminate},
                _=>null
            };
        };
        _historyGrid.CellToolTipTextNeeded+=(_,e)=>{
            if(e.RowIndex<0||e.RowIndex>=_history.Length)return;
            var row=_history[e.RowIndex];
            if(e.ColumnIndex==3)e.ToolTipText=DisplayNames.Stage(row.Stage);
            if(e.ColumnIndex==4)e.ToolTipText=row.Synchronized switch{true=>"Передано",false=>"Ожидает",_=>"Нет данных"};
        };
        _historyGrid.SelectionChanged+=(_,_)=>UpdateHistoryButton();
        _historyOpen.Click+=async(_,_)=>await OpenHistoryPreviewAsync();
        _historyGrid.CellDoubleClick+=async(_,e)=>{if(e.RowIndex>=0)await OpenHistoryPreviewAsync();};
        _toolbar.Controls.AddRange(_tabs);
        _lineStatus.Controls.AddRange([_rollPlcGroup,_palletPlcGroup,.._applicatorCpuTitles,.._applicatorCpus]);
        foreach(var preview in new[]{_rollPreview,_palletPreview}){
            preview.AutoRotateToFit=true;preview.Cursor=Cursors.Hand;preview.ContextMenuStrip=_labelActions;
        }
        _labelActions.Opening+=(_,e)=>e.Cancel=_labelActions.SourceControl is not LabelPreview {Preview:{Png:not null}};
        _labelActions.Items.Add("Просмотр и печать…",null,(_,_)=>{
            if(_labelActions.SourceControl is LabelPreview {Preview:{} image})ShowImage(image);
        });
        _rollPreview.Click+=async(_,_)=>await OpenTemplateAsync(MarkerId.Roll,_rollPreview);
        _palletPreview.Click+=async(_,_)=>await OpenTemplateAsync(_palletPreviewMarker,_palletPreview);
        _eknAlert.Visible=false;_eknAlert.ForeColor=Theme.Red;_eknAlert.AutoEllipsis=true;
        _product.Controls.AddRange([_productCaption,_productName,_eknAlert,.._productLabels,.._productValues]);
        _roll.Controls.AddRange([_rollTitle,.._rollLabels,.._rollValues,_rollPreview,_rollBypassLabel,_rollDisabled,_templateModes[0]]);
        _pallet.Controls.AddRange([_palletTitle,.._palletLabels,.._palletValues,_palletPreview,_palletBypassLabel,_palletSide1Disabled,_palletSide2Disabled,_palletTemplateLabel,_templateModes[1],_templateModes[2]]);
        _markerRow.Controls.AddRange(_markers);Controls.Add(_markerRow);_markerRow.BringToFront();
        _journal.Controls.AddRange([_journalTitle,_grid,_rollRecoveryPanel]);
        _status.Controls.AddRange([.._statusIcons,_syncError,_clockDisplay]);
        _syncError.ForeColor=Theme.Red;_syncError.Visible=false;
        _clockDisplay.TextAlign=ContentAlignment.MiddleRight;
        _statusIcons[(int)StatusGlyph.Service].DoubleClick+=async(_,_)=>await StartOrRestartServiceAsync(pipeName);
        _statusIcons[(int)StatusGlyph.LocalDatabase].ContextMenuStrip=_localDatabaseActions;
        _localDatabaseActions.Opening+=(_,e)=>e.Cancel=_online||!(_client.IsFormTest||WindowsRegistrySettings.IsAdministrator);
        _localDatabaseActions.Items.Add("Восстановить доступ к локальной базе",null,async(_,_)=>{
            SetTab(SettingsTab);
            await _settings.RecoverLocalAccessAsync();
        });
        _rollRecoveryPanel.Controls.AddRange([_rollRecoveryTitle,_rollRecoveryMessage,_retryApplication,_manualApplied]);
        _rollRecoveryPanel.Visible=false;
        _recoveryHints.SetToolTip(_manualApplied,"Только после фактического ручного наклеивания напечатанной этикетки.");
        _retryApplication.Click+=async(_,_)=>{var pending=_snapshot?.RollRecoveries?.FirstOrDefault();if(pending is not null)await SendAsync(CommandKind.RetryApplication,jobId:pending.JobId);};
        _manualApplied.Click+=async(_,_)=>{
            var recovery=_snapshot?.RollRecoveries?.FirstOrDefault();
            if(recovery is null)return;
            if(MessageBox.Show(this,"Этикетка наклеена?","Ручное нанесение",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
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
        _rollDisabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.Roll,_rollDisabled);
        _palletSide1Disabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.PalletSide1,_palletSide1Disabled);
        _palletSide2Disabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.PalletSide2,_palletSide2Disabled);
        foreach(var id in Enum.GetValues<MarkerId>()) {
            var box=_templateModes[(int)id];
            box.Click+=async(_,_)=>await SendAsync(CommandKind.SetManualTemplateMode,id,enabled:!box.Checked);
        }
        foreach(var marker in _markers)marker.Command=MarkerCommandAsync;
        _client.SnapshotReceived+=snapshot=>OnUi(()=>ObserveSnapshot(snapshot));
        _client.ConnectionChanged+=online=>OnUi(()=>{if(!online||!_online)_snapshotRevision=-1;_online=online;_openPreview?.SetOnline(online);Render();});
        _client.PreviewReceived+=()=>OnUi(Render);
        _clock.Tick+=(_,_)=>{
            bool dimmed=(Environment.TickCount64/500)%2==0;
            if(_cpuAlarmDimmed==dimmed)return;
            _cpuAlarmDimmed=dimmed;
            _rollPlcGroup.SetCpuBlinkPhase(_cpuAlarmDimmed);
            _palletPlcGroup.SetCpuBlinkPhase(_cpuAlarmDimmed);
            _winderService.SetCpuBlinkPhase(_cpuAlarmDimmed);
            _palletizerService.SetCpuBlinkPhase(_cpuAlarmDimmed);
            foreach(var marker in _markers)marker.SetBlinkPhase(_cpuAlarmDimmed);
            foreach(var cpu in _applicatorCpus)cpu.SetBlinkPhase(_cpuAlarmDimmed);
            foreach(var card in _serviceCards)card.SetCpuBlinkPhase(_cpuAlarmDimmed);
            if(_cpuAlarmDimmed)return;
            _clockDisplay.Text=DateTime.Now.ToString("dd.MM.yyyy  HH:mm:ss");UpdateExchangeAge();
        };
        Shown+=async(_,_)=>{
            _ = Task.Run(()=>_client.PollAsync(_stop.Token));
            _clockDisplay.Text=DateTime.Now.ToString("dd.MM.yyyy  HH:mm:ss");
            _clock.Start();Render();
            if(openSettings)await OpenTabAsync(SettingsTab);
            if(serviceAction||startService){await StartOrRestartServiceAsync(pipeName,standalone:true,startOnly:startService);Close();}
        };
        foreach(var label in new[]{_rollTitle,_palletTitle}.Concat(_rollLabels).Concat(_palletLabels))label.TextAlign=ContentAlignment.MiddleCenter;
        _ready=true;SetTab(0);PerformLayout();
    }
    private void SetTab(int selected) {
        if(selected!=ProductionTab)_returnToMarkingAfterBatch=false;
        _selectedTab=selected;
        _batches.SetProductionActive(selected==ProductionTab);
        foreach(var control in new Control[]{_product,_roll,_pallet,_lineStatus,_markerRow})control.Visible=selected==0;
        UpdateJournalVisibility();
        _tabSurface.Visible=selected!=0;
        var pages=new Control[]{_historyPage,_articles,_settings,_servicePage};
        for(int i=0;i<pages.Length;i++)pages[i].Visible=selected==i+1;
        for(int i=0;i<_tabs.Length;i++)_tabs[i].Selected=i==selected;
        if(_ready)PerformLayout();
    }
    private async Task OpenTabAsync(int index) {
        if(index==SettingsTab&&!_client.IsFormTest&&!WindowsRegistrySettings.IsAdministrator) {
            try {
                var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")){UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory};
                start.ArgumentList.Add("--open-settings");
                if(Process.Start(start) is not null)Close();
            } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223){ShowNotice("Открытие настроек отменено. Нужны права администратора компьютера.",MessageBoxIcon.Warning);}
            return;
        }
        SetTab(index);
        if(index==ArticlesTab)await _articles.RefreshAsync();
        if(index==ProductionTab&&_showBatches)await _batches.RefreshAsync();
        if(index==SettingsTab)await _settings.ActivateAsync();
        if(index==ServiceTab&&_snapshot is {} snapshot)UpdateService(snapshot);
    }
    private void ShowBatches(bool visible) {
        if(!visible)_returnToMarkingAfterBatch=false;
        _showBatches=visible;
        _batchView.Text=visible?"ИЗДЕЛИЯ":"ПАРТИИ";
        _historyGrid.Visible=_historyOpen.Visible=!visible;
        _batches.Visible=visible;
    }
    private void ShowImage(LabelPreviewImage image) {
        using var dialog=new Form{Text="Этикетка",StartPosition=FormStartPosition.CenterParent,
            ClientSize=new(1060,720),MinimizeBox=false};
        var preview=new PreviewsPanel(_client){Dock=DockStyle.Fill};
        dialog.Controls.Add(preview);
        preview.SetOnline(_online);
        preview.ShowImage(image);
        _openPreview=preview;
        try {dialog.ShowDialog(this);}
        finally {_openPreview=null;}
    }
    private async Task OpenTemplateAsync(MarkerId marker,LabelPreview view) {
        if(_openingTemplate||!_online||_snapshot is not {} snapshot)return;
        _openingTemplate=true;
        try {
            var request=new UiRequest(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:marker,
                ProductEkn:snapshot.Product.Code,PreviewSource:PreviewArticleSource.Local);
            var data=await _client.SendAsync(request,_stop.Token);
            if(IsDisposed||!_online||_selectedTab!=0||_snapshot?.Product!=snapshot.Product)return;
            if(!data.Accepted)throw new InvalidOperationException(data.Message);
            string? file=data.ArticlePreview?.TemplateFile;
            if(file is not null&&Path.GetExtension(file).Equals(".mxl",StringComparison.OrdinalIgnoreCase)) {
                _settings.OpenTemplateEditor(file,marker,data.ArticlePreview,this);
                _selectedTemplates.Remove(marker);
                Render();
            } else if(view.Preview is {} image&&image.Info.Marker==marker)ShowImage(image);
            else ShowNotice("Нет изображения макета.",MessageBoxIcon.Information);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){ShowNotice(ex.Message,MessageBoxIcon.Warning);}
        finally {_openingTemplate=false;}
    }
    private bool ServiceIsRunning() {
        if(_online)return true;
        if(_client.IsFormTest)return false;
        try {
            if(!Mutex.TryOpenExisting(@"Global\PackLabelling.Equipment",out var active))return false;
            using(active){
                try{if(!active.WaitOne(0))return true;}
                catch(AbandonedMutexException){}
                active.ReleaseMutex();return false;
            }
        } catch(UnauthorizedAccessException){return true;}
    }
    private async Task StartServiceAsync(string pipeName) {
        if(ServiceIsRunning()||_serviceStarting)return;
        _serviceStarting=true;_startService.Enabled=false;
        try {await StartOrRestartServiceAsync(pipeName,startOnly:true);}
        finally {_serviceStarting=false;Render();}
    }
    private async Task StartOrRestartServiceAsync(string pipeName,bool standalone=false,bool startOnly=false) {
        try {
            if(!_client.IsFormTest&&!WindowsRegistrySettings.IsAdministrator) {
                var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")){
                    UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory
                };
                start.ArgumentList.Add(startOnly?"--start-service":"--service-action");
                start.ArgumentList.Add("--pipe");
                start.ArgumentList.Add(pipeName);
                using var process=Process.Start(start);
                return;
            }
            await _settings.StartOrRestartServiceAsync(startOnly:startOnly);
        } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223) {}
        catch(Exception ex) when(!_stop.IsCancellationRequested) {
            if(standalone)MessageBox.Show(this,ex.Message,"Служба PackLabelling",MessageBoxButtons.OK,MessageBoxIcon.Error);
            else ShowNotice(ex.Message,MessageBoxIcon.Error);
        }
    }
    private void UpdateJournalVisibility() {
        bool recovery=_snapshot?.RollRecoveries?.Length>0;
        _journal.Visible=_selectedTab==0;
        _rollRecoveryPanel.Visible=recovery;
        _journalTitle.Visible=_grid.Visible=!recovery;
    }
    private void ShowNotice(string message,MessageBoxIcon icon) {
        if(IsDisposed||Disposing||_stop.IsCancellationRequested||string.IsNullOrWhiteSpace(message))return;
        var notice=(message,icon);
        if(!_notices.Contains(notice))_notices.Enqueue(notice);
        ScheduleNotice();
    }
    private void ScheduleNotice() {
        if(_noticeScheduled||_batchChecking||_notices.Count==0||!IsHandleCreated||IsDisposed||Disposing||_stop.IsCancellationRequested)return;
        _noticeScheduled=true;
        BeginInvoke(new Action(()=>{
            try {
                if(IsDisposed||Disposing||_stop.IsCancellationRequested)return;
                var notice=_notices.Peek();
                string title=notice.Icon switch {
                    MessageBoxIcon.Error=>"Ошибка",
                    MessageBoxIcon.Warning=>"Предупреждение",
                    _=>"Сообщение"
                };
                MessageBox.Show(this,notice.Message,title,MessageBoxButtons.OK,notice.Icon);
            } finally {
                _notices.Dequeue();
                _noticeScheduled=false;
                if(!IsDisposed&&!Disposing&&!_stop.IsCancellationRequested) {
                    ScheduleNotice();
                }
            }
        }));
    }
    private void UpdateHistoryButton()=>_historyOpen.Enabled=_online&&!_historyLoading&&_historyGrid.CurrentCell is {} cell&&cell.RowIndex<_history.Length;
    private async Task OpenHistoryPreviewAsync() {
        if(_historyLoading||!_online||_historyGrid.CurrentCell is not {} cell||cell.RowIndex>=_history.Length)return;
        var row=_history[cell.RowIndex];_historyLoading=true;UpdateHistoryButton();
        try {
            var image=await _client.GetPreviewAsync(row.Id,_stop.Token);
            if(!IsDisposed&&_selectedTab==ProductionTab&&!_showBatches)ShowImage(image);
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){if(!IsDisposed)ShowNotice(ex.Message,MessageBoxIcon.Error);}
        finally{if(!IsDisposed){_historyLoading=false;UpdateHistoryButton();}}
    }
    private void OnUi(Action action) {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke(action);}catch(InvalidOperationException){ }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(!_ready)return;
        const int gap=6,margin=9,headerHeight=60,tabGap=8,productHeight=74;
        int w=ClientSize.Width,h=ClientSize.Height,contentTop=headerHeight+gap;
        int column=Math.Max(1,(w-2*margin-2*gap)/3),usable=column*3+2*gap;
        _toolbar.SetBounds(0,0,w,headerHeight);
        int tabWidth=Math.Max(1,(usable-(_tabs.Length-1)*tabGap)/_tabs.Length);
        for(int i=0;i<_tabs.Length;i++)
            _tabs[i].SetBounds(margin+i*(tabWidth+tabGap),0,tabWidth,headerHeight);
        _product.SetBounds(margin,contentTop,usable,productHeight+(_eknAlert.Visible?20:0));
        const int batchWidth=176,valueTop=28,valueHeight=40,nameLeft=202;
        int dateLeft=usable-gap-batchWidth,batchLeft=dateLeft-gap-batchWidth;
        int nameWidth=Math.Max(1,batchLeft-gap-nameLeft);
        int[] px=[gap,batchLeft,dateLeft];int[] pw=[190,batchWidth,batchWidth];
        for(int i=0;i<3;i++) {
            _productLabels[i].SetBounds(px[i]+6,4,pw[i]-6,24);
            _productValues[i].SetBounds(px[i],valueTop,pw[i],valueHeight);
        }
        _productCaption.SetBounds(208,4,nameWidth-6,24);
        _productName.SetBounds(nameLeft,valueTop,nameWidth,valueHeight);
        _eknAlert.SetBounds(nameLeft+6,_productName.Bottom+2,nameWidth-6,18);
        int statusTop=h-40,journalTop=statusTop-gap-130;
        int mainTop=_product.Bottom+gap,mainHeight=Math.Max(350,journalTop-gap-mainTop);
        int markerWidth=(usable-6*gap)/3,rollWidth=markerWidth+2*gap;
        const int inset=12,dataWidth=124,markerHeight=164;
        const int lineWidth=LineStatusCard.CardWidth+2*inset,lineHeight=2*LineStatusCard.CardHeight+gap+2*inset+3*(6+16+CpuIndicators.PreferredHeight);
        _roll.SetBounds(margin,mainTop,rollWidth,mainHeight-2*gap-markerHeight);
        _pallet.SetBounds(_roll.Right+gap,mainTop,Math.Max(1,usable-rollWidth-lineWidth-2*gap),mainHeight-2*gap-markerHeight);
        _lineStatus.SetBounds(_pallet.Right+gap,mainTop,lineWidth,Math.Min(lineHeight,mainHeight-2*gap-markerHeight));
        _rollPlcGroup.SetBounds(inset,inset,LineStatusCard.CardWidth,LineStatusCard.CardHeight);
        _palletPlcGroup.SetBounds(inset,_rollPlcGroup.Bottom+gap,LineStatusCard.CardWidth,LineStatusCard.CardHeight);
        int plcTop=_palletPlcGroup.Bottom;
        for(int i=0;i<_applicatorCpus.Length;i++){
            _applicatorCpuTitles[i].SetBounds(inset+8,plcTop+6,LineStatusCard.CardWidth-16,16);
            _applicatorCpus[i].SetBounds(inset+8,plcTop+22,LineStatusCard.CardWidth-16,CpuIndicators.PreferredHeight);
            plcTop=_applicatorCpus[i].Bottom;
        }
        int markerTop=mainHeight-gap-markerHeight,previewLeft=inset+dataWidth+inset;
        int rw=Math.Min(Math.Min(474,_roll.Width-previewLeft-inset),(markerTop-inset-gap)*4/3),rh=(int)Math.Round(rw*.75);
        int palletPreviewWidth=Math.Min(738,Math.Min(_pallet.Width-previewLeft-inset,(markerTop-inset-gap)*3/2));
        int palletPreviewHeight=(int)Math.Round(palletPreviewWidth*2d/3);
        _rollPreview.SetBounds(previewLeft,inset,rw,rh);
        _palletPreview.SetBounds(previewLeft,inset,palletPreviewWidth,palletPreviewHeight);
        foreach(var pair in new[]{(_rollTitle,_rollLabels,_rollValues),(_palletTitle,_palletLabels,_palletValues)}) {
            pair.Item1.SetBounds(inset-8,inset,dataWidth+16,36);
            for(int i=0;i<pair.Item2.Length;i++) {
                pair.Item2[i].SetBounds(inset,48+i*48,dataWidth,18);
                pair.Item3[i].SetBounds(inset,pair.Item2[i].Bottom,dataWidth,30);
            }
        }
        int bypassTop=_rollValues[^1].Bottom+gap;
        _rollBypassLabel.TextAlign=_palletBypassLabel.TextAlign=_palletTemplateLabel.TextAlign=ContentAlignment.MiddleCenter;
        _rollBypassLabel.SetBounds(inset,bypassTop,dataWidth,16);
        _palletBypassLabel.Bounds=_rollBypassLabel.Bounds;
        _rollDisabled.SetBounds(inset,_rollBypassLabel.Bottom,dataWidth,52);
        _palletSide1Disabled.SetBounds(inset,_rollDisabled.Top,dataWidth/2,52);
        _palletSide2Disabled.SetBounds(_palletSide1Disabled.Right,_rollDisabled.Top,dataWidth/2,52);
        int templateTop=_rollDisabled.Bottom+gap;
        _palletTemplateLabel.SetBounds(inset,templateTop,dataWidth,16);
        _templateModes[0].SetBounds(inset,templateTop,dataWidth,68);
        _templateModes[1].SetBounds(inset,_palletTemplateLabel.Bottom,dataWidth/2,52);
        _templateModes[2].SetBounds(_templateModes[1].Right,_palletTemplateLabel.Bottom,dataWidth/2,52);
        _markerRow.SetBounds(margin,mainTop+markerTop,usable,markerHeight+gap);
        int cardWidth=(usable-4*gap)/3;
        for(int position=0;position<_markers.Length;position++)_markers[position].SetBounds(gap+position*(cardWidth+gap),0,cardWidth,markerHeight);
        _journal.SetBounds(margin,journalTop,usable,130);
        _journalTitle.SetBounds(inset,10,usable-2*inset,24);_grid.SetBounds(inset,40,Math.Max(1,usable-2*inset),84);
        _rollRecoveryPanel.SetBounds(0,0,usable,130);
        _rollRecoveryTitle.SetBounds(12,4,Math.Max(1,usable-24),24);
        _rollRecoveryMessage.SetBounds(12,32,Math.Max(1,usable-24),24);
        _retryApplication.SetBounds(12,64,Math.Max(150,(usable-36)/2),56);
        _manualApplied.SetBounds(24+(usable-36)/2,64,Math.Max(150,(usable-36)/2),56);
        _status.SetBounds(0,statusTop,w,40);
        _tabSurface.SetBounds(margin,contentTop,usable,Math.Max(1,statusTop-contentTop-gap));
        var page=_tabSurface.ClientRectangle;
        foreach(var view in new Control[]{_historyPage,_articles,_settings,_servicePage})view.SetBounds(0,0,page.Width,page.Height);
        _historyHeading.SetBounds(12,8,Math.Max(1,page.Width-536),48);
        _batchView.SetBounds(page.Width-492,8,212,56);
        _historyOpen.SetBounds(page.Width-268,8,256,56);
        _historyGrid.SetBounds(12,76,Math.Max(1,page.Width-24),Math.Max(1,page.Height-88));
        _batches.Bounds=_historyGrid.Bounds;
        _serviceState.SetBounds(12,6,Math.Max(1,page.Width-270),40);
        _startService.SetBounds(page.Width-254,6,242,40);
        int serviceToolbarTop=page.Height-52;
        _applicatorJournals.SetBounds(page.Width-630,serviceToolbarTop,240,40);
        _plcExchange.SetBounds(page.Width-378,serviceToolbarTop,202,40);
        _plcDb.SetBounds(page.Width-164,serviceToolbarTop,152,40);
        int serviceLineWidth=(page.Width-24)/2;
        _winderService.SetBounds(9,52,serviceLineWidth,LineSignalsPanel.ContentHeight);
        _palletizerService.SetBounds(15+serviceLineWidth,52,serviceLineWidth,LineSignalsPanel.ContentHeight);
        _serviceList.SetBounds(6,58+LineSignalsPanel.ContentHeight,Math.Max(1,page.Width-12),ServiceEquipmentCard.ContentHeight+6);
        for(int i=0;i<_statusIcons.Length;i++)_statusIcons[i].SetBounds(12+i*48,0,40,40);
        _clockDisplay.SetBounds(w-268,0,256,40);
        _syncError.SetBounds(212,0,Math.Max(1,_clockDisplay.Left-224),40);
    }
    private void Render() {
        var s=_snapshot;Text=_client.IsFormTest?"PackLabelling — ТЕСТ ФОРМЫ · без оборудования и БД":(s?.Configuration?.LineNumber>0?$"PackLabelling — линия № {s.Configuration.LineNumber}":"PackLabelling — маркировка продукции")+
            (s?.Simulation==true?" · ИМИТАЦИЯ":"")+(!_online?" · Нет связи со службой":"");
        _tabs[0].Enabled=!_sending;_tabs[ProductionTab].Enabled=_online&&s is not null;
        _tabs[ArticlesTab].Enabled=_online&&s is not null;_tabs[SettingsTab].Enabled=!_sending;
        _rollPreview.Enabled=_palletPreview.Enabled=_online&&_snapshotRevision>=0&&!string.IsNullOrWhiteSpace(s?.Product.Code);
        _startService.Enabled=!ServiceIsRunning()&&!_serviceStarting;
        var batchChanges=_online?s?.BatchChanges??[]:[];
        _batchPrompts.IntersectWith(batchChanges);
        if(!_online||(!_batchChecking&&batchChanges.Length==0))_returnToMarkingAfterBatch=false;
        _settings.Observe(_online);_batches.ObserveBatchRequest(batchChanges.Length>0,_batchChecking);UpdateHistoryButton();
        var pending=s?.RollRecoveries?.FirstOrDefault();
        UpdateJournalVisibility();
        if(pending is not null) {
            _rollRecoveryTitle.Text=DisplayNames.Marker(pending.Marker)+" · ОШИБКА НАНЕСЕНИЯ";
            _rollRecoveryMessage.Text=$"Изделие № {pending.UnitNumber}";
            _recoveryHints.SetToolTip(_rollRecoveryMessage,$"Попыток: {pending.Attempts} · QR: {pending.QrCode}");

            _manualApplied.Enabled=_online&&!_sending&&s?.DatabaseConnected==true&&s.Configuration?.Blocked!=true&&
                s.Markers.All(m=>!m.Busy&&!m.CanApply)&&s.Marking?.RollAutomaticBusy!=true&&s.Marking?.PalletAutomaticBusy!=true&&
                s.Plcs.Any(p=>p.Role==(pending.Marker==MarkerId.Roll?PlcRole.RollApplicator:pending.Marker==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator)&&p.CanCommand);
            _retryApplication.Enabled=_manualApplied.Enabled;
        }
        UpdateStatusBar(_online&&_snapshotRevision>=0?s:null);
        UpdateMarkingCheckBox(_rollDisabled,MarkerId.Roll,s);
        UpdateMarkingCheckBox(_palletSide1Disabled,MarkerId.PalletSide1,s);
        UpdateMarkingCheckBox(_palletSide2Disabled,MarkerId.PalletSide2,s);
        UpdateEknAlert(s);
        ShowOperatorProblems(s);
        foreach(var marker in _markers) {
            var id=Array.IndexOf(_markers,marker) switch{0=>MarkerId.Roll,1=>MarkerId.PalletSide1,_=>MarkerId.PalletSide2};
            var role=id switch{MarkerId.Roll=>PlcRole.RollApplicator,MarkerId.PalletSide1=>PlcRole.PalletSide1Applicator,_=>PlcRole.PalletSide2Applicator};
            var view=s?.Markers.Single(m=>m.Id==id);
            bool automaticCycle=id==MarkerId.Roll?s?.Marking?.RollAutomaticBusy==true:s?.Marking?.PalletAutomaticBusy==true;
            bool manual=_online&&!_sending&&s is {DatabaseConnected:true}&&s.Configuration?.Blocked!=true&&!automaticCycle;
            var template=_templateModes[(int)id];
            template.Checked=_online&&view?.UseManualTemplate==true;
            template.Enabled=manual&&view is {ManualTemplateFile:not null,CanChangeTemplate:true};
            _deviceNotes.SetToolTip(template,view?.ManualTemplateFile);
            var plc=s?.Plcs.FirstOrDefault(p=>p.Role==role);
            _applicatorCpus[(int)id].SetView(plc,_online,DateTimeOffset.UtcNow);
            marker.SetView(view,manual,_online,plc,s?.Marking?.IsEnabled(id)!=false,automaticCycle,_sending);
        }
        var rollLine=s?.Plcs.SingleOrDefault(p=>p.Role==PlcRole.RollLine);
        var palletLine=s?.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletLine);
        var now=DateTimeOffset.UtcNow;
        _rollPlcGroup.SetView(rollLine,_online,now);
        _palletPlcGroup.SetView(palletLine,_online,now,s?.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletSide2Line));
        UpdateExchangeAge();
        if(s is null)return;
        _productName.Text=s.Product.Name;_productValues[0].Text=string.IsNullOrWhiteSpace(s.Product.Code)?"—":s.Product.Code;_productValues[1].Text=s.Product.Batch;_productValues[2].Text=string.IsNullOrWhiteSpace(s.Product.Code)?"—":s.Product.BatchDate.ToString("dd.MM.yyyy");
        _rollValues[0].Text=s.Roll?.Number??"—";_rollValues[1].Text=s.Roll is null||s.Roll.LengthMetres<=0?"—":$"{s.Roll.LengthMetres:0.###}";
        _palletValues[0].Text=s.Pallet?.Number??"—";_palletValues[1].Text=s.Pallet is null||s.Pallet.RollCount<=0?"—":s.Pallet.RollCount.ToString();
        RenderPreview(_rollPreview,s,MarkerId.Roll,s.Roll);
        var side=s.Marking?.IsEnabled(MarkerId.PalletSide1)!=false?MarkerId.PalletSide1:MarkerId.PalletSide2;
        if(s.Pallet is {} pallet) {
            string hash=LabelIdentity.UnitHash(pallet);
            var latest=(s.Previews??[]).Where(p=>p.Marker!=MarkerId.Roll&&p.UnitSha256==hash).MaxBy(p=>p.CreatedUtc);
            if(latest is not null)side=latest.Marker;
        }
        _palletPreviewMarker=side;
        RenderPreview(_palletPreview,s,side,s.Pallet);
        UpdateJournal();
        if(!_history.SequenceEqual(s.History)) {
            Guid? selected=_historyGrid.CurrentCell is {} old&&old.RowIndex<_history.Length?_history[old.RowIndex].Id:null;
            _history=s.History;_historyGrid.RowCount=_history.Length;_historyGrid.Invalidate();
            int index=selected is {} id?Array.FindIndex(_history,x=>x.Id==id):-1;
            if(index>=0)_historyGrid.CurrentCell=_historyGrid[0,index];UpdateHistoryButton();
        }
        if(CanCheckBatch())foreach(var change in batchChanges) {
            if(_batchPrompts.Contains(change))continue;
            BeginInvoke(new Action(async()=>{
                if(CanCheckBatch()&&HasBatchRequest(change)&&_batchPrompts.Add(change))
                    await CheckBatchRequestAsync(change);
            }));
            break;
        }
    }
    private bool CanCheckBatch()=>_online&&!_batchChecking&&!_sending&&!_noticeScheduled&&
        !IsDisposed&&!Disposing&&IsHandleCreated&&Enabled&&!_stop.IsCancellationRequested;
    private bool HasBatchRequest(BatchChangeRequest request)=>_snapshot?.BatchChanges?.Contains(request)==true;

    private async Task CheckBatchRequestAsync(BatchChangeRequest request) {
        if(!CanCheckBatch()||!HasBatchRequest(request))return;
        _batchChecking=true;
        _batches.ObserveBatchRequest(true,true);
        bool refreshBatches=_selectedTab!=ProductionTab||!_showBatches;
        try {
            if(refreshBatches) {
                if(_selectedTab==0)_returnToMarkingAfterBatch=true;
                ShowBatches(true);
                SetTab(ProductionTab);
            }
            var lookup=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.LookupBatchProduct,
                BatchChange:request,CurrentErpBatchOnly:true),_stop.Token);
            if(!IsDisposed)ObserveSnapshot(lookup.Snapshot);
            if(IsDisposed||!_online||!HasBatchRequest(request)||_selectedTab!=ProductionTab||!_showBatches)return;
            if(!lookup.Accepted||lookup.BatchProduct is not {} candidate) {
                ShowNotice(lookup.Message,MessageBoxIcon.Warning);
                return;
            }
            var product=candidate.Product;
            string? number=null;DateOnly? date=null;
            if(candidate is {Offline:true,CanEditBatch:true}) {
                if(!ReadLocalBatch(candidate,out number,out date))return;
            } else {
                string question=candidate.Offline?"Выбрать локальную партию?":"Выбрать текущую партию?";
                string message=$"{question}{Environment.NewLine}{Environment.NewLine}EKN {product.Code} · партия {product.Batch} · {product.BatchDate:dd.MM.yyyy}";
                if(MessageBox.Show(this,message,"Смена партии",MessageBoxButtons.YesNo,
                    candidate.Offline?MessageBoxIcon.Warning:MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            }
            if(!_online||!HasBatchRequest(request))return;
            var confirmation=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ConfirmBatchProduct,
                BatchChange:request,SelectionToken:candidate.Token,BatchNumber:number,BatchDate:date),_stop.Token);
            if(IsDisposed)return;
            ObserveSnapshot(confirmation.Snapshot);
            if(!confirmation.Accepted) {
                ShowNotice(confirmation.Message,MessageBoxIcon.Warning);
                return;
            }
            if(_returnToMarkingAfterBatch&&_snapshot?.BatchChanges is not {Length:>0})
                SetTab(0);
            else refreshBatches=true;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){ShowNotice(ex.Message,MessageBoxIcon.Error);}
        finally {
            if(refreshBatches&&_online&&_selectedTab==ProductionTab&&_showBatches&&!IsDisposed&&!_stop.IsCancellationRequested)
                await _batches.RefreshAsync();
            _batchChecking=false;
            if(!IsDisposed&&!Disposing&&!_stop.IsCancellationRequested){ScheduleNotice();Render();}
        }
    }
    private bool ReadLocalBatch(BatchProductCandidate candidate,out string? number,out DateOnly? date) {
        var product=candidate.Product;
        using var dialog=new Form{Text="Локальная партия",ClientSize=new(440,200),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false};
        var article=Theme.Label($"EKN {product.Code} · {product.Name}",17);
        article.SetBounds(12,8,416,32);
        var numberLabel=Theme.Label("Партия",17);
        numberLabel.SetBounds(12,49,170,32);
        var dateLabel=Theme.Label("Дата партии",17);
        dateLabel.SetBounds(12,91,170,32);
        var batch=new TextBox{Font=Theme.ActionFont,Text=product.Batch,MaxLength=10};
        batch.SetBounds(186,49,242,32);
        var batchDate=new DateTimePicker{Font=Theme.ActionFont,Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy"};
        batchDate.SetBounds(186,91,242,32);
        var current=product.BatchDate.ToDateTime(TimeOnly.MinValue);
        if(current>=batchDate.MinDate&&current<=batchDate.MaxDate)batchDate.Value=current;
        var accept=Theme.Button("Выбрать");
        accept.SetBounds(12,144,200,44);
        accept.DialogResult=DialogResult.OK;
        var cancel=Theme.Button("Отмена");
        cancel.SetBounds(228,144,200,44);
        cancel.DialogResult=DialogResult.Cancel;
        dialog.AcceptButton=accept;dialog.CancelButton=cancel;
        dialog.Controls.AddRange([article,numberLabel,dateLabel,batch,batchDate,accept,cancel]);
        bool selected=dialog.ShowDialog(this)==DialogResult.OK;
        number=selected?batch.Text.Trim():null;
        date=selected?DateOnly.FromDateTime(batchDate.Value):null;
        return selected;
    }
    private void UpdateEknAlert(UiSnapshot? snapshot) {
        var mismatch=_online?snapshot?.BatchChanges?.FirstOrDefault(x=>x.Kind==UnitKind.Roll&&
            !string.Equals(x.LineProductCode.Trim(),x.SelectedProductCode.Trim(),StringComparison.Ordinal)):null;
        _eknAlert.Text=mismatch is null?"":$"НАМОТЧИК · EKN не совпадает · линия {mismatch.LineProductCode} · выбран {mismatch.SelectedProductCode}";
        _deviceNotes.SetToolTip(_eknAlert,_eknAlert.Text);
        bool visible=mismatch is not null;
        if(_eknAlert.Visible!=visible&&_selectedTab==0){_eknAlert.Visible=visible;PerformLayout();}
        else if(_selectedTab!=0)_eknAlert.Visible=visible;
    }
    private void UpdateMarkingCheckBox(MarkingCheckBox box,MarkerId marker,UiSnapshot? snapshot) {
        box.ObserveMode(snapshot?.Marking?.IsEnabled(marker)!=false,snapshot?.Marking?.IsDisablePending(marker)==true);
        box.Enabled=_online&&!box.RequestInFlight;
    }
    private void UpdateService(UiSnapshot s) {
        if(_selectedTab!=ServiceTab)return;
        PlcRole[] roles=[PlcRole.RollApplicator,PlcRole.PalletSide1Applicator,PlcRole.PalletSide2Applicator];
        var now=DateTimeOffset.UtcNow;
        _winderService.SetView(s.Plcs.SingleOrDefault(p=>p.Role==PlcRole.RollLine),null,_online,s.Product.Code,now);
        _palletizerService.SetView(s.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletLine),
            s.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletSide2Line),_online,s.Product.Code,now);
        for(int i=0;i<roles.Length;i++) {
            var plc=s.Plcs.SingleOrDefault(p=>p.Role==roles[i]);
            var io=s.ServiceIo?.FirstOrDefault(x=>x.PlcId==plc?.Id);
            var marker=(MarkerId)i;
            bool roll=marker==MarkerId.Roll;
            bool idle=s.Markers.Where(m=>(m.Id==MarkerId.Roll)==roll).All(m=>!m.Busy&&!m.CanApply)&&
                (roll?s.Marking?.RollAutomaticBusy!=true:s.Marking?.PalletAutomaticBusy!=true);
            bool canWrite=_online&&!_sending&&s.Marking?.IsEnabled(marker)==false&&plc?.CanCommand==true&&
                io?.ServiceModeActive==true&&idle&&s.Configuration?.Blocked!=true;
            _serviceCards[i].SetView(plc,io,_online,canWrite,s.Marking?.IsEnabled(marker)==false,
                canReset:!_sending&&s.Configuration?.Blocked!=true);
            _serviceCards[i].SetAlarm(s.ApplicatorAlarms?.FirstOrDefault(a=>a.Marker==(MarkerId)i),_online);
        }
    }
    private void UpdateStatusBar(UiSnapshot? current) {
        string service=_client.IsFormTest?"Тест формы":_online?"Служба запущена":"Нет связи со службой";
        _statusIcons[(int)StatusGlyph.Service].ShowState(service+" · Двойной щелчок — запуск или перезапуск",_online?Theme.Green:Theme.Red);

        var marking=current?.Marking;
        string mode=marking switch {
            {RollAutomaticReady:true,PalletAutomaticReady:true}=>"Авто: оба узла",
            {RollAutomaticReady:true}=>"Авто: рулон",
            {PalletAutomaticReady:true}=>"Авто: поддон",
            null=>"Режим неизвестен",
            _=>"Авто: ожидание"
        };
        bool automatic=marking is {RollAutomaticReady:true} or {PalletAutomaticReady:true};
        _statusIcons[(int)StatusGlyph.Mode].ShowState(current?.Configuration?.RestartRequired==true?"Требуется перезапуск службы":mode,
            current?.Configuration?.Blocked==true?Color.DarkOrange:automatic?Theme.Green:Theme.Muted);

        var local=_statusIcons[(int)StatusGlyph.LocalDatabase];
        var remote=_statusIcons[(int)StatusGlyph.RemoteDatabase];
        bool simulation=current?.Simulation==true;
        var sync=current?.Databases;
        bool failed=!simulation&&!string.IsNullOrWhiteSpace(sync?.Error);
        _syncError.Visible=failed;
        if(current is null||simulation) {
            string state=simulation?"имитация":"нет данных";
            local.ShowState("Локальная база: "+state,Theme.Muted);
            remote.ShowState("1С: "+state,Theme.Muted);
            return;
        }
        if(current.DatabaseConnected)local.ShowState("Локальная база на связи",Theme.Green);
        else if(current.Problems?.Any(problem=>problem.Id=="local-sql")==false)local.ShowState("Проверка локальной базы",Theme.Muted);
        else local.ShowState("Нет связи с локальной базой",Theme.Red);
        if(sync is null) {
            remote.ShowState("1С: нет данных",Theme.Muted);
            return;
        }
        string connection=sync.RemoteConnected?"1С на связи":"1С: автономный режим";
        string queue=current.DatabaseConnected?$"К синхронизации: {sync.PendingRecords}":"Очередь синхронизации недоступна";
        string details=connection+Environment.NewLine+queue;
        if(failed)details+=Environment.NewLine+sync.Error;
        remote.ShowState(details,failed?Theme.Red:sync.RemoteConnected?Theme.Green:Color.DarkOrange);
    }
    private void UpdateExchangeAge() {
        if(_snapshot is {} snapshot)UpdateService(snapshot);
    }
    private void RenderPreview(LabelPreview control,UiSnapshot snapshot,MarkerId marker,UnitData? unit) {
        if(!_online){_selectedTemplates.Clear();control.ShowPreview(null);return;}
        var info=(snapshot.Previews??[]).SingleOrDefault(p=>p.Marker==marker);
        if(unit is not null&&unit.Product==snapshot.Product&&info?.UnitSha256==LabelIdentity.UnitHash(unit)) {
            var image=_client.CachedPreview(info.JobId);
            control.ShowPreview(image,image is null?"Загрузка этикетки…":null);return;
        }
        if(_client.IsFormTest||string.IsNullOrWhiteSpace(snapshot.Product.Code)){control.ShowPreview(null);return;}
        var articleRevision=snapshot.Article?.CachedUtc;
        bool manual=snapshot.Markers.Single(m=>m.Id==marker).UseManualTemplate;
        if(!_selectedTemplates.TryGetValue(marker,out var current)||current.Product!=snapshot.Product||
            current.ArticleRevision!=articleRevision||current.Manual!=manual) {
            _selectedTemplates[marker]=(snapshot.Product,articleRevision,manual,null,"Загрузка макета…");
            _=LoadSelectedTemplateAsync(marker,snapshot.Product,articleRevision,manual);
            current=_selectedTemplates[marker];
        }
        control.ShowPreview(current.Image,current.Error);
    }
    private async Task LoadSelectedTemplateAsync(MarkerId marker,ProductData product,DateTimeOffset? articleRevision,bool manual) {
        LabelPreviewImage? image=null;
        string? error=null;
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadSelectedTemplatePreview,marker,product.Code),_stop.Token);
            if(reply.Accepted)image=reply.Preview;else error=reply.Message;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){return;}
          catch(Exception){error="Макет недоступен.";}
        if(IsDisposed||!_online||_snapshot?.Product!=product||!_selectedTemplates.TryGetValue(marker,out var current)||
            current.Product!=product||current.ArticleRevision!=articleRevision||current.Manual!=manual)return;
        _selectedTemplates[marker]=(product,articleRevision,manual,image,error);
        Render();
    }
    private void ShowOperatorProblems(UiSnapshot? snapshot) {
        if(!_online||_snapshotRevision<0||snapshot?.Problems is not {} problems)return;
        foreach(string id in _operatorProblems.Keys.Where(k=>!problems.Any(p=>p.Id==k)).ToArray())_operatorProblems.Remove(id);
        var changed=problems.Where(p=>_operatorProblems.GetValueOrDefault(p.Id)!=p.Message).ToArray();
        foreach(var problem in changed)_operatorProblems[problem.Id]=problem.Message;
        if(changed.Length>0)ShowNotice(string.Join(Environment.NewLine,changed.Select(p=>p.Message).Distinct()),MessageBoxIcon.Error);
    }
    private void UpdateJournal() {
        if(_snapshot is null)return;long latest=_snapshot.Journal.FirstOrDefault()?.Id??0;if(latest==_journalVersion)return;
        _journalVersion=latest;_rows=_snapshot.Journal;int scroll=Math.Max(0,_grid.FirstDisplayedScrollingRowIndex);_grid.RowCount=_rows.Length;
        if(scroll>0&&scroll<_grid.RowCount)_grid.FirstDisplayedScrollingRowIndex=scroll;_grid.Invalidate();

    }
    private async Task MarkerCommandAsync(MarkerId id,CommandKind kind) {
        if(kind!=CommandKind.PrintAndApply){await SendAsync(kind,id);return;}
        using var dialog=new Form{Text="Печать и нанесение",StartPosition=FormStartPosition.CenterParent,
            ClientSize=new(360,172),FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false};
        var caption=Theme.Label(id==MarkerId.Roll?"Номер рулона":"Номер поддона",18);
        caption.SetBounds(12,8,336,32);
        var input=new TextBox{Font=Theme.Font(24),MaxLength=10};
        input.SetBounds(12,43,336,40);
        input.KeyPress+=(_,e)=>e.Handled=!char.IsControl(e.KeyChar)&&!char.IsAsciiDigit(e.KeyChar);
        var accept=Theme.Button("ПЕЧАТЬ И НАНЕСЕНИЕ");accept.SetBounds(12,98,336,56);
        accept.Enabled=false;
        input.TextChanged+=(_,_)=>accept.Enabled=uint.TryParse(input.Text,out var number)&&number>0;
        accept.DialogResult=DialogResult.OK;dialog.AcceptButton=accept;dialog.Controls.AddRange([caption,input,accept]);
        if(dialog.ShowDialog(this)==DialogResult.OK)await SendAsync(kind,id,manualUnitNumber:input.Text);
    }
    private async Task SendAsync(CommandKind kind,MarkerId? marker=null,string? productCode=null,UnitKind? unitKind=null,bool? enabled=null,string? plcId=null,string? outputName=null,bool? outputState=null,Guid? jobId=null,string? manualUnitNumber=null) {
        if(!_online) {if(kind is CommandKind.Reset or CommandKind.Print or CommandKind.PrintAndApply)ShowNotice("Нет связи со службой оборудования.",MessageBoxIcon.Error);return;}
        if(_sending) {if(kind==CommandKind.Reset)ShowNotice("Выполняется предыдущая команда. Повторите сброс после её завершения.",MessageBoxIcon.Warning);return;}
        _sending=true;Render();
        try {var reply=await _client.SendAsync(new(Guid.NewGuid(),kind,marker,productCode,UnitKind:unitKind,Enabled:enabled,PlcId:plcId,OutputName:outputName,OutputState:outputState,JobId:jobId,ManualUnitNumber:manualUnitNumber),_stop.Token);
            if(!IsDisposed) {
                ObserveSnapshot(reply.Snapshot);
                if(!reply.Accepted)ShowNotice(reply.Message,MessageBoxIcon.Error);
            }}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
        catch(Exception){if(!_stop.IsCancellationRequested&&!IsDisposed)ShowNotice("Связь со службой прервана. Проверьте журнал перед повтором команды.",MessageBoxIcon.Error);}
        finally{if(!IsDisposed){_sending=false;Render();}}
    }
    private void ObserveSnapshot(UiSnapshot snapshot) {
        if(snapshot.Revision<_snapshotRevision)return;
        _snapshotRevision=snapshot.Revision;_snapshot=snapshot;Render();
    }
    private async Task ChangeMarkingAsync(MarkerId marker,MarkingCheckBox box) {
        if(!_online||box.RequestInFlight)return;
        bool enabled=box.BeginChange();Render();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.SetMarking,Marker:marker,UnitKind:marker==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet,Enabled:enabled),_stop.Token);
            if(IsDisposed)return;ObserveSnapshot(reply.Snapshot);
            if(!reply.Accepted)ShowNotice((enabled?"Маркировка не включена: ":"Маркировка не отключена: ")+reply.Message,MessageBoxIcon.Error);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception){if(!IsDisposed&&!_stop.IsCancellationRequested)ShowNotice("Переключение не подтверждено: нет ответа службы. Проверьте состояние и журнал перед повтором.",MessageBoxIcon.Error);}
        finally {
            if(!IsDisposed){box.EndChange(_snapshot?.Marking?.IsEnabled(marker)!=false,_snapshot?.Marking?.IsDisablePending(marker)==true);Render();}
        }
    }
    // Render the actual child controls at their layout bounds. A CI desktop can clamp a top-level
    // native window even when its requested client layout is larger than the monitor.
    internal Bitmap RenderLayout() {
        PerformLayout();
        var bitmap=new Bitmap(ClientSize.Width,ClientSize.Height);
        try {
            using var graphics=Graphics.FromImage(bitmap);graphics.Clear(BackColor);
            foreach(var control in Controls.Cast<Control>().Reverse()) {
                if(!control.Visible||control.Width<1||control.Height<1)continue;
                using var part=new Bitmap(control.Width,control.Height);
                control.DrawToBitmap(part,new Rectangle(Point.Empty,control.Size));
                graphics.DrawImageUnscaled(part,control.Location);
            }
            return bitmap;
        } catch {bitmap.Dispose();throw;}
    }
    internal async Task CheckOfflineSettingsAsync() {
        await OpenTabAsync(SettingsTab);if(_selectedTab!=SettingsTab||_online)throw new InvalidOperationException("Settings did not open without an equipment connection.");
        _settings.CheckOfflineSettings();CheckLayout();
    }
    internal string CheckLayout() {
        PerformLayout();foreach(var marker in _markers)marker.CheckLayout();
        if(_markers.Any(m=>m.Size!=_markers[0].Size||m.Parent!=_markerRow))
            throw new InvalidOperationException("Marker cards lost their shared row or unique identities.");
        foreach(var marker in _markers)if(!marker.Parent!.ClientRectangle.Contains(marker.Bounds)||marker.Parent.Height-marker.Bottom!=6)
            throw new InvalidOperationException("Marker card must fit inside its parent with a 6px bottom inset.");
        if(_markerRow.Top-(_roll.Top+_rollPreview.Bottom)<6||_markerRow.Top-(_pallet.Top+_palletPreview.Bottom)<6)
            throw new InvalidOperationException("Applicator row overlaps a preview.");
        for(int position=0;position<_markers.Length;position++)if(_markers[position].Left!=6+position*(_markers[0].Width+6))throw new InvalidOperationException("Applicator cards must follow the fixed production order.");
        foreach(var pair in new[]{(_roll,_rollPreview,4d/3),(_pallet,_palletPreview,1.5)}) {
            if(!pair.Item1.ClientRectangle.Contains(pair.Item2.Bounds)||pair.Item2.Top!=12||pair.Item2.Left!=148||
                Math.Abs(pair.Item2.Width-pair.Item2.Height*pair.Item3)>2)throw new InvalidOperationException("Preview alignment or aspect differs.");
        }
        foreach(var pair in new[]{(_rollDisabled,_roll,_rollPreview),(_palletSide1Disabled,_pallet,_palletPreview),(_palletSide2Disabled,_pallet,_palletPreview),
            (_templateModes[0],_roll,_rollPreview),(_templateModes[1],_pallet,_palletPreview),(_templateModes[2],_pallet,_palletPreview)}) {
            var box=pair.Item1;
            int fieldsBottom=pair.Item2==_roll?_rollValues[^1].Bottom:_palletValues[^1].Bottom;
            if(!box.Font.Equals(_rollDisabled.Font)||!pair.Item2.ClientRectangle.Contains(box.Bounds)||box.Height<52||box.Width<60||box.Top<fieldsBottom||box.Right>pair.Item3.Left-6||box.Bottom>_markerRow.Top-pair.Item2.Top-6)
                throw new InvalidOperationException("Touch marking checkboxes must fit the data column without overlapping previews or markers.");
        }
        if(_journal.Controls.OfType<Button>().Any(b=>b.Text is "ПУСК" or "ПАУЗА")||_grid.Right!=_journal.Width-12)
            throw new InvalidOperationException("Global start/pause controls remained or the journal did not reclaim their width.");
        if(_status.Bottom!=ClientSize.Height||_status.Top-_journal.Bottom!=6)
            throw new InvalidOperationException("Status bar placement differs.");
        if(_tabs.Select(t=>t.Width).Distinct().Count()!=1)throw new InvalidOperationException("Navigation tabs must have equal widths.");
        for(int i=0;i<_tabs.Length;i++) {
            if(_tabs[i].Top!=0||_tabs[i].Bottom!=_toolbar.Height||(i>0&&_tabs[i].Left-_tabs[i-1].Right!=8))
                throw new InvalidOperationException("Tabs must share the top edge and join the page with 8px gaps.");
        }
        if(_toolbar.Controls.Count!=_tabs.Length)throw new InvalidOperationException("The toolbar must only contain the navigation tabs.");
        _tabs[_selectedTab].CheckTopCorners();
        _tabs[(_selectedTab+1)%_tabs.Length].CheckTopCorners();
        if(_lineStatus.Left!=_pallet.Right+6||_lineStatus.Top!=_pallet.Top||_lineStatus.Right!=_product.Right||
            _lineStatus.Bottom>_markerRow.Top-6||_palletPlcGroup.Top!=_rollPlcGroup.Bottom+6)
            throw new InvalidOperationException("Line PLC status must occupy its own panel to the right of the pallet.");
        if(_roll.Bottom>_markerRow.Top-6||_pallet.Bottom>_markerRow.Top-6)
            throw new InvalidOperationException("Item panels overlap marker cards.");
        LayoutAudit.Check(_lineStatus);
        foreach(var cpu in _applicatorCpus)cpu.CheckLayout();
        foreach(var group in new[]{_rollPlcGroup,_palletPlcGroup}) {
            if(group.Parent!=_lineStatus||!_lineStatus.ClientRectangle.Contains(group.Bounds))
                throw new InvalidOperationException("Line PLC status is outside its panel.");
            group.CheckLayout();
        }
        LayoutAudit.Check(_product);LayoutAudit.Check(_journal);LayoutAudit.Check(_rollRecoveryPanel);
        if(_productValues[1].Size!=_productValues[2].Size)
            throw new InvalidOperationException("Batch number and date fields must have the same size.");
        if(_productValues.Any(value=>value.Top!=_productName.Top||value.Height!=_productName.Height||!value.Font.Equals(_productName.Font)))
            throw new InvalidOperationException("Product values must share one baseline, height and font.");
        foreach(var pair in new[]{(_rollTitle,_rollLabels,_rollValues),(_palletTitle,_palletLabels,_palletValues)}) {
            if(pair.Item1.Left+pair.Item1.Width/2!=pair.Item3[0].Left+pair.Item3[0].Width/2||
                TextRenderer.MeasureText(pair.Item1.Text,pair.Item1.Font).Width>pair.Item1.Width||pair.Item1.TextAlign!=ContentAlignment.MiddleCenter)
                throw new InvalidOperationException("Data column title alignment differs.");
            for(int i=0;i<pair.Item2.Length;i++)if(pair.Item2[i].TextAlign!=ContentAlignment.MiddleCenter||pair.Item2[i].Left!=12||pair.Item3[i].Left!=12||pair.Item3[i].Width!=124)
                throw new InvalidOperationException("Data fields must be centered in identical vertical columns.");
        }
        if(_roll.BackColor!=_pallet.BackColor||_roll.BackColor!=_journal.BackColor||_markers.Any(m=>m.BackColor.GetBrightness()<=_roll.BackColor.GetBrightness()))
            throw new InvalidOperationException("Widget levels must share colors and marker cards must be lighter.");
        return JsonSerializer.Serialize(new{ClientSize,tabs=_tabs.Select(t=>new{t.Text,t.Bounds,t.Selected}),roll=_rollPreview.Bounds,pallet=_palletPreview.Bounds,
            lineStatus=_lineStatus.Bounds,markers=_markers.Select(m=>m.LayoutDescription()),
            markingCheckboxes=new[]{_rollDisabled,_palletSide1Disabled,_palletSide2Disabled}.Select(c=>new{c.Name,c.Bounds,c.Checked,c.Enabled}),status=_status.Bounds},
            new JsonSerializerOptions{WriteIndented=true});
    }
    internal async Task CheckTabPagesAsync(string screenshot) {
        var requestedSize=ClientSize;
        LabelPrinterSetupForm.CheckLayoutSizes();
        ServiceEquipmentCard.CheckResponsiveLayout();
        MarkingCheckBox.CheckPendingDisplay();
        if(_client.IsFormTest&&_snapshot is {} baseline) {
            var remote=_statusIcons[(int)StatusGlyph.RemoteDatabase];
            UpdateStatusBar(baseline with {Simulation=false,DatabaseConnected=true,Databases=new(false,37,null,"Ошибка передачи")});
            if(!_syncError.Visible||remote.AccessibleDescription?.Contains("К синхронизации: 37")!=true)
                throw new InvalidOperationException("The synchronization error or pending count is missing.");
            UpdateStatusBar(null);
            if(_syncError.Visible||remote.AccessibleDescription!="1С: нет данных")
                throw new InvalidOperationException("The status bar retained stale synchronization details.");
            UpdateStatusBar(baseline);
        }
        LineStatusCard.CheckRequestDisplay();
        SignalLamp.CheckStates();
        await CheckMarkingSwitchesAsync();
        LabelPreview.CheckReducedBorders(screenshot+".thin-borders");
        int windows=Application.OpenForms.Count;
        try {
            for(int tab=0;tab<_tabs.Length;tab++) {
                await OpenTabAsync(tab);await Task.Delay(100);ClientSize=requestedSize;PerformLayout();
                if(Application.OpenForms.Count!=windows||Controls.Cast<Control>().SelectMany(Descendants).Any(c=>c is Form))
                    throw new InvalidOperationException("A navigation section opened another window.");
                if(_tabs.Count(t=>t.Selected)!=1||!_tabs[tab].Selected)throw new InvalidOperationException("Navigation selected multiple pages.");
                if(tab==ProductionTab){
                    LayoutAudit.Check(_historyPage);
                    if(_client.IsFormTest){
                        ShowBatches(true);await _batches.CheckAsync();LayoutAudit.Check(_historyPage);
                        using(var batchesImage=RenderLayout())batchesImage.Save(screenshot+".batches.png",System.Drawing.Imaging.ImageFormat.Png);
                        ShowBatches(false);
                    }
                }
                if(tab==ArticlesTab){await _articles.CheckEditingAsync();_articles.CheckLayout();}
                if(tab==SettingsTab)_settings.CheckLayout();
                if(tab==ServiceTab) {
                    LayoutAudit.Check(_servicePage);
                    _winderService.CheckLayout();
                    _palletizerService.CheckLayout();
                    if(_client.IsFormTest){using var exchange=new PlcExchangeForm(_client,_snapshot?.Plcs??[]);await exchange.CheckAsync();}
                    if(_client.IsFormTest){using var journals=new ApplicatorJournalForm(_client);await journals.CheckAsync();}
                    _serviceList.PerformLayout();
                    if(_serviceList.AutoScroll||_serviceList.VerticalScroll.Visible||_serviceList.HorizontalScroll.Visible||_serviceList.Controls.Count!=3)
                        throw new InvalidOperationException("Service equipment must occupy three columns without scrolling.");
                    foreach(var card in _serviceCards){card.CheckLayout();if(!_serviceList.ClientRectangle.Contains(card.Bounds))throw new InvalidOperationException("Service equipment column is clipped.");}
                    if(_client.IsFormTest&&_snapshot is {} serviceSnapshot) {
                        _winderService.CheckUnknown(serviceSnapshot.Plcs.SingleOrDefault(p=>p.Role==PlcRole.RollLine),null);
                        _palletizerService.CheckUnknown(serviceSnapshot.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletLine),
                            serviceSnapshot.Plcs.SingleOrDefault(p=>p.Role==PlcRole.PalletSide2Line));
                        PlcRole[] roles=[PlcRole.RollApplicator,PlcRole.PalletSide1Applicator,PlcRole.PalletSide2Applicator];
                        for(int i=0;i<roles.Length;i++){var plc=serviceSnapshot.Plcs.Single(p=>p.Role==roles[i]);_serviceCards[i].CheckStaleSignals(plc,serviceSnapshot.ServiceIo?.Single(x=>x.PlcId==plc.Id));}
                        UpdateService(serviceSnapshot);
                    }
                }
                ClientSize=requestedSize;
                using var image=RenderLayout();
                if(image.Size!=requestedSize)throw new InvalidOperationException("Tab screenshot has the wrong client size.");
                image.Save(screenshot+".tab-"+tab+".png",System.Drawing.Imaging.ImageFormat.Png);
            }
            if(_client.IsFormTest) {
                using var previewTest=new Form{ClientSize=requestedSize};
                var preview=new PreviewsPanel(_client){Bounds=previewTest.ClientRectangle};
                previewTest.Controls.Add(preview);previewTest.Show(this);
                preview.SetOnline(_online);
                await preview.CheckArticlePreviewAsync(Path.GetDirectoryName(screenshot));preview.CheckLayout();
            }
            await ArticlesPanel.CheckVirtualCatalogAsync();
            if(_client.IsFormTest)FormDemoData.Check();
        } finally {SetTab(0);}
        static IEnumerable<Control> Descendants(Control root) {
            yield return root;foreach(Control child in root.Controls)foreach(var item in Descendants(child))yield return item;
        }
    }
    private async Task CheckMarkingSwitchesAsync() {
        if(!_client.IsFormTest||_snapshot is null)return;
        foreach(var pair in new[]{(MarkerId.Roll,_rollDisabled),(MarkerId.PalletSide1,_palletSide1Disabled),(MarkerId.PalletSide2,_palletSide2Disabled)}) {
            var before=_snapshot;bool checkedBefore=pair.Item2.Checked;
            await ChangeMarkingAsync(pair.Item1,pair.Item2);
            if(pair.Item2.Checked==checkedBefore||pair.Item2.Pending)throw new InvalidOperationException("A marking checkbox did not switch after acknowledgement.");
            ObserveSnapshot(before);
            if(pair.Item2.Checked==checkedBefore)throw new InvalidOperationException("An older snapshot undid a confirmed marking switch.");
            await ChangeMarkingAsync(pair.Item1,pair.Item2);
            if(pair.Item2.Checked!=checkedBefore||pair.Item2.Pending)throw new InvalidOperationException("A marking checkbox could not switch back.");
        }
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_recoveryHints.Dispose();_deviceNotes.Dispose();_stop.Cancel();_clock.Stop();_client.Dispose();base.OnFormClosed(e);}
    protected override void Dispose(bool disposing){if(disposing){_labelActions.Dispose();_localDatabaseActions.Dispose();_clock.Dispose();_stop.Cancel();_client.Dispose();}base.Dispose(disposing);}
}








