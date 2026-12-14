using System.Text.Json;
using System.Diagnostics;
using PackLabelling.Infrastructure;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed partial class MainForm : Form {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private readonly EquipmentClient _client = null!;
    private readonly bool _screenSaver;
    private readonly CancellationTokenSource _stop=new();
    private UiSnapshot? _snapshot;
    private long _snapshotRevision=-1;
    private bool _online,_sending,_ready,_historyLoading,_batchChecking;
    private const int ProductionTab=1,LayoutsTab=2,ArticlesTab=3,SettingsTab=4,ServiceTab=5;
    private int _selectedTab;
    private long _journalVersion=-1;
    private JournalEntry[] _rows=[];
    private readonly HashSet<BatchChangeRequest> _batchPrompts=[];
    private readonly NavigationTab[] _tabs;
    private readonly CpuIndicators[] _applicatorCpus;
    private readonly Label[] _applicatorCpuTitles;
    private bool _serviceStarting;
    private MarkerId _palletPreviewMarker=MarkerId.PalletSide1;
    private readonly ToolTip _deviceNotes=new();
    private readonly Label[] _productLabels;
    private readonly Label[] _productValues;
    private readonly Label[] _rollLabels;
    private readonly Label[] _rollValues;
    private readonly Label[] _palletLabels;
    private readonly Label[] _palletValues;
    private readonly MarkingCheckBox[] _templateModes;
    private readonly ComboBox[] _templateFiles;
    private readonly HashSet<MarkerId> _choosingTemplate=[];
    private sealed record ManualTemplateChoice(string File) {public override string ToString()=>Path.GetFileName(File);}
    private readonly MarkerControl[] _markers;
    private readonly StatusIndicator[] _statusIcons;
    private readonly ContextMenuStrip _localDatabaseActions=new();
    private readonly ContextMenuStrip _labelActions=new();
    private readonly ToolTip _recoveryHints=new();
    private PlcExchangeForm? _plcExchangeForm;
    private PlcDbForm? _plcDbForm;
    private readonly Dictionary<MarkerId,(ProductData Product,DateTimeOffset? ArticleRevision,string? Manual,LabelPreviewImage? Image,string? Error)> _selectedTemplates=[];
    private ApplicatorJournalForm? _applicatorJournalForm;
    private readonly ServiceEquipmentCard[] _serviceCards;
    private PreviewsPanel? _openPreview;
    private bool _openingTemplate;
    private const int BatchProductsPageSize=100;
    private PrintHistoryRow[] _recentHistory=[];
    private DateTimeOffset? _lastPrintedRollSync;
    private long? _viewedBatchId;
    private int _batchProductsOffset;
    private int _batchProductsRequest;
    private bool _hasMoreBatchProducts;
    private bool _returnToMarkingAfterBatch;
    private PrintHistoryRow[] _history=[];
    private (string Message,DateTimeOffset Until)? _commandStatus;
    private readonly System.Windows.Forms.Timer _clock=new(){Interval=50};
    private bool _cpuAlarmDimmed;
    private Label _historyHeading => _historyPage.HistoryHeading;
    private DataGridView _historyGrid => _historyPage.HistoryGrid;
    private RoundedButton _historyOpen => _historyPage.HistoryOpen;
    private BatchesPanel _batches => _historyPage.Batches;
    private Label _serviceState => _servicePage.ServiceState;
    private LineSignalsPanel _winderService => _servicePage.WinderService;
    private LineSignalsPanel _palletizerService => _servicePage.PalletizerService;
    private TableLayoutPanel _serviceList => _servicePage.ServiceList;
    private RoundedButton _applicatorJournals => _servicePage.ApplicatorJournals;
    private RoundedButton _plcExchange => _servicePage.PlcExchange;
    private RoundedButton _plcDb => _servicePage.PlcDb;
    private RoundedButton _startService => _servicePage.StartService;

    public MainForm()
    {
        InitializeComponent();
        _tabs = [_markingTab, _productionTab, _layoutsTab, _articlesTab, _settingsTab, _serviceTab];
        _applicatorCpus = [_applicatorCpu1, _applicatorCpu2, _applicatorCpu3];
        _applicatorCpuTitles = [_applicatorTitle1, _applicatorTitle2, _applicatorTitle3];
        _productLabels = [_eknCaption, _batchCaption, _dateCaption];
        _productValues = [_eknValue, _batchValue, _dateValue];
        _rollLabels = [_rollNumberCaption, _rollLengthCaption];
        _rollValues = [_rollNumberValue, _rollLengthValue];
        _palletLabels = [_palletNumberCaption, _rollCountCaption];
        _palletValues = [_palletNumberValue, _rollCountValue];
        _templateModes = [_rollManualTemplate, _palletSide1ManualTemplate, _palletSide2ManualTemplate];
        _templateFiles = [_rollTemplateFiles, _palletTemplateFiles1, _palletTemplateFiles2];
        _markers = [_marker1, _marker2, _marker3];
        _statusIcons = [_serviceIndicator, _modeIndicator, _localDatabaseIndicator, _remoteDatabaseIndicator];
        _serviceCards = [_servicePage.RollApplicator, _servicePage.PalletSide1Applicator, _servicePage.PalletSide2Applicator];
    }

    private readonly Icon? _applicationIcon;

    public MainForm(string pipeName,bool formTest=false,bool openSettings=false,bool serviceAction=false,bool startService=false,bool screenSaver=false) : this() {
        _screenSaver=screenSaver;
        _applicationIcon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        if(_applicationIcon is not null)Icon=_applicationIcon;
        _client = new EquipmentClient(pipeName, formTest, readOnly:screenSaver);
        _articles.Connect(_client, _stop.Token);
        _settings.Connect(_client, _stop.Token, () => _snapshot);
        if(!screenSaver)_settings.EditRequested+=OpenSettingsAsAdministrator;
        _batches.Connect(_client, _stop.Token);
        _rollPlcGroup.EnableRuntimeLayout();
        _palletPlcGroup.EnableRuntimeLayout();
        foreach (var cpu in _applicatorCpus)
            cpu.EnableRuntimeLayout();
        _winderService.EnableRuntimeLayout(false);
        _palletizerService.EnableRuntimeLayout(true);
        foreach (var card in _serviceCards)
            card.EnableRuntimeLayout();
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        Bounds=Screen.FromPoint(Cursor.Position).Bounds;
        _exit.Click+=(_,_)=>Close();
        _layouts.Connect(_client,_stop.Token,()=>_snapshot?.Product.Code);
        _batches.BatchCheckRequested+=async()=>{
            if(_snapshot?.BatchChanges?.FirstOrDefault() is {} request)await CheckBatchRequestAsync(request);
        };
        _batches.BatchSelectionRequested+=SelectManualBatchAsync;
        _batches.ViewedBatchChanged+=()=>_=ReadBatchProductsAsync();
        _historyPage.PreviousProducts.Click+=async(_,_)=>await ReadBatchProductsAsync(_batchProductsOffset-BatchProductsPageSize);
        _historyPage.NextProducts.Click+=async(_,_)=>await ReadBatchProductsAsync(_batchProductsOffset+BatchProductsPageSize);
        if(!screenSaver)_startService.Click+=async(_,_)=>await StartServiceAsync(pipeName);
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
        for(int i=0;i<_serviceCards.Length;i++) {
            var card=_serviceCards[i];
            card.OutputRequested=(plc,output,active)=>SendAsync(CommandKind.SetServiceOutput,plcId:plc,outputName:output,outputState:active);
            var marker=(MarkerId)i;
            card.ResetRequested=()=>ResetServiceApplicatorAsync(marker);
        }
        _historyGrid.CellValueNeeded+=(_,e)=>{
            if(e.RowIndex<0||e.RowIndex>=_history.Length)return;
            var row=_history[e.RowIndex];
            e.Value=e.ColumnIndex switch {
                0=>row.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"),
                1=>DisplayNames.Marker(row.Marker),
                2=>row.UnitNumber,
                3=>row.Stage==JobStage.Applied,
                4=>row.Synchronized switch{true=>CheckState.Checked,false=>CheckState.Unchecked,_=>CheckState.Indeterminate},
                5=>row.Qr,
                _=>null
            };
        };
        _historyGrid.CellToolTipTextNeeded+=(_,e)=>{
            if(e.RowIndex<0||e.RowIndex>=_history.Length)return;
            var row=_history[e.RowIndex];
            if(e.ColumnIndex==3)e.ToolTipText=DisplayNames.Stage(row.Stage);
            if(e.ColumnIndex==4)e.ToolTipText=row.Synchronized switch{true=>"Передано",false=>"Ожидает",_=>"Нет данных"};
            if(e.ColumnIndex==5)e.ToolTipText=row.Qr;
        };
        _historyGrid.SelectionChanged+=(_,_)=>UpdateHistoryButton();
        _historyOpen.Click+=async(_,_)=>await OpenHistoryPreviewAsync();
        _historyGrid.CellDoubleClick+=async(_,e)=>{if(e.RowIndex>=0)await OpenHistoryPreviewAsync();};
        foreach(var preview in new[]{_rollPreview,_palletPreview}){
            preview.AutoRotateToFit=true;
            if(!screenSaver){preview.Cursor=Cursors.Hand;preview.ContextMenuStrip=_labelActions;}
        }
        _labelActions.Opening+=(_,e)=>e.Cancel=_labelActions.SourceControl is not LabelPreview {Preview:{Png:not null}};
        _labelActions.Items.Add("Просмотр и печать…",null,(_,_)=>{
            if(_labelActions.SourceControl is LabelPreview {Preview:{} image})ShowImage(image);
        });
        _rollPreview.Click+=async(_,_)=>await OpenTemplateAsync();
        _palletPreview.Click+=async(_,_)=>await OpenTemplateAsync();
        if(!screenSaver) {
            _statusIcons[(int)StatusGlyph.Service].DoubleClick+=async(_,_)=>await StartOrRestartServiceAsync(pipeName);
            _statusIcons[(int)StatusGlyph.LocalDatabase].ContextMenuStrip=_localDatabaseActions;
        }
        _localDatabaseActions.Opening+=(_,e)=>e.Cancel=_online||!(_client.IsFormTest||WindowsRegistrySettings.IsAdministrator);
        _localDatabaseActions.Items.Add("Восстановить доступ к локальной базе",null,async(_,_)=>{
            SetTab(SettingsTab);
            await _settings.RecoverLocalAccessAsync();
        });
        _recoveryHints.SetToolTip(_manualApplied,"Только после фактического ручного наклеивания напечатанной этикетки.");
        _retryApplication.Click+=async(_,_)=>{var pending=_snapshot?.RollRecoveries?.FirstOrDefault();if(pending is not null)await SendAsync(CommandKind.RetryApplication,jobId:pending.JobId);};
        _manualApplied.Click+=async(_,_)=>{
            var recovery=_snapshot?.RollRecoveries?.FirstOrDefault();
            if(recovery is not null)await SendAsync(CommandKind.ConfirmManualRollApplied,jobId:recovery.JobId);
        };
        _syncError.Click+=(_,_)=>{if(_snapshot?.RollRecoveries is {Length:>0})SetTab(0);};
        _grid.CellValueNeeded+=(_,e)=>{if(e.RowIndex>=_rows.Length)return;var r=_rows[e.RowIndex];
            e.Value=e.ColumnIndex switch{0=>r.Time.ToLocalTime().ToString("HH:mm:ss"),1=>r.Zone,2=>r.Message,3=>r.State,_=>""};};
        for(int i=0;i<_tabs.Length;i++){int index=i;_tabs[i].Click+=async(_,_)=>await OpenTabAsync(index);}
        _rollDisabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.Roll,_rollDisabled);
        _palletSide1Disabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.PalletSide1,_palletSide1Disabled);
        _palletSide2Disabled.Click+=async(_,_)=>await ChangeMarkingAsync(MarkerId.PalletSide2,_palletSide2Disabled);
        foreach(var id in Enum.GetValues<MarkerId>()) {
            var box=_templateModes[(int)id];
            var list=_templateFiles[(int)id];
            box.Click+=async(_,_)=>await ToggleLocalTemplateAsync(id);
            list.SelectionChangeCommitted+=async(_,_)=>{
                if(list.SelectedItem is ManualTemplateChoice choice) {
                    if(id!=MarkerId.Roll)_palletPreviewMarker=id;
                    await SendAsync(CommandKind.SetManualTemplateMode,id,enabled:true,previewTemplate:choice.File);
                }
            };
            list.DropDownClosed+=(_,_)=>{
                _choosingTemplate.Remove(id);
                Render();
            };
        }
        for (int i = 0; i < _markers.Length; i++)
        {
            _markers[i].Connect((MarkerId)i);
            if(!screenSaver)_markers[i].Command = MarkerCommandAsync;
        }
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
            if(screenSaver)return;
            if(openSettings)await OpenTabAsync(SettingsTab);
            if(serviceAction||startService) {
                if(await StartOrRestartServiceAsync(pipeName,startOnly:startService))Close();
                else SetTab(ServiceTab);
            }
        };
        _ready=true;
        _responsiveLayout.Start(
            (_historyHeading, new Rectangle(12, 372, 1324, 44)),
            (_historyPage.RollCount, new Rectangle(1344, 372, 150, 44)),
            (_historyOpen, new Rectangle(1634, 372, 256, 44)),
            (_historyPage.PreviousProducts, new Rectangle(1502, 372, 56, 44)),
            (_historyPage.NextProducts, new Rectangle(1566, 372, 56, 44)),
            (_historyGrid, new Rectangle(12, 424, 1878, 452)),
            (_batches, new Rectangle(12, 8, 1878, 356)),
            (_serviceState, new Rectangle(12, 6, 1632, 40)),
            (_startService, new Rectangle(1648, 6, 242, 40)),
            (_applicatorJournals, new Rectangle(1272, 836, 240, 40)),
            (_plcExchange, new Rectangle(1524, 836, 202, 40)),
            (_plcDb, new Rectangle(1738, 836, 152, 40)),
            (_winderService, new Rectangle(9, 52, 939, 128)),
            (_palletizerService, new Rectangle(954, 52, 939, 128)),
            (_serviceList, new Rectangle(6, 186, 1890, 344)),
            (_markingTab, new Rectangle(9, 0, 285, 60)),
            (_productionTab, new Rectangle(302, 0, 285, 60)),
            (_layoutsTab, new Rectangle(595, 0, 285, 60)),
            (_articlesTab, new Rectangle(888, 0, 285, 60)),
            (_settingsTab, new Rectangle(1181, 0, 285, 60)),
            (_serviceTab, new Rectangle(1474, 0, 285, 60)),
            (_eknCaption, new Rectangle(12, 4, 184, 24)),
            (_eknValue, new Rectangle(6, 28, 190, 40)),
            (_batchCaption, new Rectangle(1544, 4, 170, 24)),
            (_batchValue, new Rectangle(1538, 28, 176, 40)),
            (_dateCaption, new Rectangle(1726, 4, 170, 24)),
            (_dateValue, new Rectangle(1720, 28, 176, 40)),
            (_toolbar, new Rectangle(0, 0, 1920, 60)),
            (_product, new Rectangle(9, 66, 1902, 74)),
            (_productCaption, new Rectangle(208, 4, 1324, 24)),
            (_productName, new Rectangle(202, 28, 1330, 40)),
            (_eknAlert, new Rectangle(208, 70, 1324, 18)),
            (_roll, new Rectangle(9, 146, 634, 496)),
            (_pallet, new Rectangle(649, 146, 976, 496)),
            (_lineStatus, new Rectangle(1631, 146, 280, 348)),
            (_rollPlcGroup, new Rectangle(12, 12, 256, 90)),
            (_palletPlcGroup, new Rectangle(12, 108, 256, 90)),
            (_rollPreview, new Rectangle(148, 12, 474, 356)),
            (_palletPreview, new Rectangle(148, 12, 726, 484)),
            (_rollTitle, new Rectangle(4, 12, 140, 36)),
            (_palletTitle, new Rectangle(4, 12, 140, 36)),
            (_rollBypassLabel, new Rectangle(12, 150, 124, 16)),
            (_palletBypassLabel, new Rectangle(12, 150, 124, 16)),
            (_rollDisabled, new Rectangle(12, 166, 124, 52)),
            (_palletSide1Disabled, new Rectangle(12, 166, 62, 52)),
            (_palletSide2Disabled, new Rectangle(74, 166, 62, 52)),
            (_palletTemplateLabel, new Rectangle(12, 224, 124, 16)),
            (_rollManualTemplate, new Rectangle(12, 224, 124, 68)),
            (_palletSide1ManualTemplate, new Rectangle(12, 240, 62, 52)),
            (_palletSide2ManualTemplate, new Rectangle(74, 240, 62, 52)),
            (_markerRow, new Rectangle(9, 648, 1902, 170)),
            (_journal, new Rectangle(9, 824, 1902, 130)),
            (_journalTitle, new Rectangle(12, 10, 1878, 24)),
            (_grid, new Rectangle(12, 40, 1878, 84)),
            (_rollRecoveryPanel, new Rectangle(0, 0, 1902, 130)),
            (_rollRecoveryTitle, new Rectangle(12, 4, 1878, 24)),
            (_rollRecoveryMessage, new Rectangle(12, 32, 1878, 24)),
            (_retryApplication, new Rectangle(12, 64, 933, 56)),
            (_manualApplied, new Rectangle(957, 64, 933, 56)),
            (_status, new Rectangle(0, 960, 1920, 40)),
            (_tabSurface, new Rectangle(9, 66, 1902, 888)),
            (_clockDisplay, new Rectangle(1652, 0, 256, 40)),
            (_syncError, new Rectangle(824, 0, 816, 40)),
            (_syncStatusText, new Rectangle(254, 0, 558, 40)),
            (_syncIndicator, new Rectangle(204, 0, 40, 40)),
            (_exit, new Rectangle(1863, 8, 48, 44)),
            (_historyPage, new Rectangle(0, 0, 1902, 888)),
            (_articles, new Rectangle(0, 0, 1902, 888)),
            (_settings, new Rectangle(0, 0, 1902, 888)),
            (_servicePage, new Rectangle(0, 0, 1902, 888)),
            (_applicatorTitle1, new Rectangle(20, 204, 240, 16)),
            (_applicatorCpu1, new Rectangle(20, 220, 240, 24)),
            (_marker1, new Rectangle(6, 0, 626, 164)),
            (_applicatorTitle2, new Rectangle(20, 250, 240, 16)),
            (_applicatorCpu2, new Rectangle(20, 266, 240, 24)),
            (_marker2, new Rectangle(638, 0, 626, 164)),
            (_applicatorTitle3, new Rectangle(20, 296, 240, 16)),
            (_applicatorCpu3, new Rectangle(20, 312, 240, 24)),
            (_marker3, new Rectangle(1270, 0, 626, 164)),
            (_rollTemplateFiles, new Rectangle(12, 294, 124, 25)),
            (_palletTemplateFiles1, new Rectangle(12, 346, 124, 25)),
            (_palletTemplateFiles2, new Rectangle(12, 374, 124, 25)),
            (_rollNumberCaption, new Rectangle(12, 48, 124, 18)),
            (_rollNumberValue, new Rectangle(12, 66, 124, 30)),
            (_rollLengthCaption, new Rectangle(12, 96, 124, 18)),
            (_rollLengthValue, new Rectangle(12, 114, 124, 30)),
            (_palletNumberCaption, new Rectangle(12, 48, 124, 18)),
            (_palletNumberValue, new Rectangle(12, 66, 124, 30)),
            (_rollCountCaption, new Rectangle(12, 96, 124, 18)),
            (_rollCountValue, new Rectangle(12, 114, 124, 30)),
            (_serviceIndicator, new Rectangle(12, 0, 40, 40)),
            (_modeIndicator, new Rectangle(60, 0, 40, 40)),
            (_localDatabaseIndicator, new Rectangle(108, 0, 40, 40)),
            (_remoteDatabaseIndicator, new Rectangle(156, 0, 40, 40)));
        PerformLayout();
        SetTab(0);
        if(screenSaver) {
            foreach(var tab in _tabs.Skip(1))tab.Enabled=false;
            _exit.Enabled=false;
        }
    }
    private void SetTab(int selected) {
        if(selected!=ProductionTab)_returnToMarkingAfterBatch=false;
        if(selected==0)_selectedTemplates.Clear();
        _selectedTab=selected;
        _batches.SetProductionActive(selected==ProductionTab);
        foreach(var control in new Control[]{_product,_roll,_pallet,_lineStatus,_markerRow})control.Visible=selected==0;
        UpdateJournalVisibility();
        _tabSurface.Visible=selected!=0;
        var pages=new Control[]{_historyPage,_layouts,_articles,_settings,_servicePage};
        for(int i=0;i<pages.Length;i++)pages[i].Visible=selected==i+1;
        for(int i=0;i<_tabs.Length;i++)_tabs[i].Selected=i==selected;
        if(_ready)PerformLayout();
    }
    private void OpenSettingsAsAdministrator() {
        try {
            var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")){UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory};
            start.ArgumentList.Add("--open-settings");
            if(Process.Start(start) is not null)Close();
        } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223) { }
        catch(Exception ex){ShowNotice(ex.Message);}
    }
    private async Task OpenTabAsync(int index) {
        if(_screenSaver)return;
        SetTab(index);
        if(index==LayoutsTab)await _layouts.ActivateAsync();
        if(index==ArticlesTab)await _articles.RefreshAsync();
        if(index==ProductionTab)await _batches.RefreshAsync();
        if(index==SettingsTab)await _settings.ActivateAsync();
        if(index==ServiceTab&&_snapshot is {} snapshot)UpdateService(snapshot);
    }
    private void ShowImage(LabelPreviewImage image) {
        using var dialog = new LabelPreviewForm(_client, _online, image);
        _openPreview = dialog.Preview;
        try {dialog.ShowDialog(this);}
        finally {_openPreview=null;}
    }
    private async Task OpenTemplateAsync() {
        if(_screenSaver||_openingTemplate||!_online||_snapshot is not {} snapshot)return;
        _openingTemplate=true;
        try {
            SetTab(LayoutsTab);
            await _layouts.OpenArticleAsync(snapshot.Product.Code);
        } finally {_openingTemplate=false;}
    }
    private async Task ToggleLocalTemplateAsync(MarkerId id) {
        if(!_online||_sending||_snapshot?.Markers.Single(m=>m.Id==id) is not {CanChangeTemplate:true} marker)return;
        if(marker.UseManualTemplate) {
            await SendAsync(CommandKind.SetManualTemplateMode,id,enabled:false);
            return;
        }
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListArticleTemplates),_stop.Token);
            if(IsDisposed)return;
            if(!reply.Accepted||reply.ArticleTemplates is not {} contents)throw new InvalidOperationException(reply.Message);
            var files=id==MarkerId.Roll?contents.Roll:contents.Pallet;
            if(files.Length==0){ShowNotice("Каталог макетов пуст.");return;}
            var list=_templateFiles[(int)id];
            list.Items.Clear();
            list.Items.AddRange(files.Select(file=>new ManualTemplateChoice(file)).Cast<object>().ToArray());
            _choosingTemplate.Add(id);
            Render();
            list.Focus();list.DroppedDown=true;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed)ShowNotice(ex.Message);}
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
    private async Task<bool> StartOrRestartServiceAsync(string pipeName,bool startOnly=false) {
        try {
            if(!_client.IsFormTest&&!WindowsRegistrySettings.IsAdministrator) {
                var start=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("Не найден путь программы.")){
                    UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory
                };
                start.ArgumentList.Add(startOnly?"--start-service":"--service-action");
                start.ArgumentList.Add("--pipe");
                start.ArgumentList.Add(pipeName);
                using var process=Process.Start(start);
                return true;
            }
            await _settings.StartOrRestartServiceAsync(startOnly:startOnly);
            return true;
        } catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223) {return false;}
        catch(Exception ex) when(!_stop.IsCancellationRequested) {
            ShowNotice(ex.Message);
            return false;
        }
    }
    private void UpdateJournalVisibility() {
        bool recovery=_snapshot?.RollRecoveries?.Length>0;
        _journal.Visible=_selectedTab==0;
        _rollRecoveryPanel.Visible=recovery;
        _journalTitle.Visible=_grid.Visible=!recovery;
    }
    private void ShowNotice(string message) {
        if(IsDisposed||Disposing||_stop.IsCancellationRequested||string.IsNullOrWhiteSpace(message))return;
        _commandStatus=(message,DateTimeOffset.UtcNow.AddSeconds(15));
        UpdateStatusBar(_online&&_snapshotRevision>=0?_snapshot:null);
    }
    private async Task ReadBatchProductsAsync(int? offset=null) {
        if(_selectedTab!=ProductionTab||IsDisposed||_stop.IsCancellationRequested)return;
        long? batch=_batches.SelectedLocalRow?.Id;
        if(batch!=_viewedBatchId) {
            _viewedBatchId=batch;
            _batchProductsOffset=0;
            _hasMoreBatchProducts=false;
            _historyPage.RollCount.Text="";
            SetBatchProducts([]);
        }
        int request=++_batchProductsRequest;
        _historyPage.PreviousProducts.Enabled=_historyPage.NextProducts.Enabled=false;
        if(batch is null or <=0)return;
        int targetOffset=Math.Max(0,offset??_batchProductsOffset);
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListBatchProducts,
                Offset:targetOffset,PageSize:BatchProductsPageSize,BatchId:batch),_stop.Token);
            if(IsDisposed||request!=_batchProductsRequest||_selectedTab!=ProductionTab)return;
            if(!reply.Accepted||reply.BatchProducts is not {} rows)throw new InvalidOperationException(reply.Message);
            _historyHeading.Text="ИЗДЕЛИЯ";
            _historyHeading.ForeColor=Theme.Ink;
            _historyPage.RollCount.Text=reply.BatchRollCount is {} count?$"Рулонов: {count}":"";
            _batchProductsOffset=targetOffset;
            _hasMoreBatchProducts=rows.Length>BatchProductsPageSize;
            SetBatchProducts(rows.Take(BatchProductsPageSize).ToArray());
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex) {
            if(IsDisposed||request!=_batchProductsRequest||_selectedTab!=ProductionTab)return;
            _historyHeading.Text=ex.Message;
            _historyHeading.ForeColor=Theme.Red;
            _historyPage.RollCount.Text="";
        } finally {
            if(!IsDisposed&&request==_batchProductsRequest) {
                _historyPage.PreviousProducts.Enabled=_batchProductsOffset>0;
                _historyPage.NextProducts.Enabled=_hasMoreBatchProducts;
            }
        }
    }

    private void SetBatchProducts(PrintHistoryRow[] rows) {
        Guid? selected=_historyGrid.CurrentCell is {} old&&old.RowIndex<_history.Length?_history[old.RowIndex].Id:null;
        _history=rows;
        _historyGrid.RowCount=rows.Length;
        _historyGrid.Invalidate();
        int index=selected is {} id?Array.FindIndex(rows,row=>row.Id==id):-1;
        if(index>=0)_historyGrid.CurrentCell=_historyGrid[0,index];
        UpdateHistoryButton();
    }

    private void UpdateHistoryButton()=>_historyOpen.Enabled=_online&&!_historyLoading&&_historyGrid.CurrentCell is {} cell&&cell.RowIndex<_history.Length;
    private async Task OpenHistoryPreviewAsync() {
        if(_historyLoading||!_online||_historyGrid.CurrentCell is not {} cell||cell.RowIndex>=_history.Length)return;
        var row=_history[cell.RowIndex];_historyLoading=true;UpdateHistoryButton();
        try {
            var image=await _client.GetPreviewAsync(row.Id,_stop.Token);
            if(!IsDisposed&&_selectedTab==ProductionTab)ShowImage(image);
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){if(!IsDisposed)ShowNotice(ex.Message);}
        finally{if(!IsDisposed){_historyLoading=false;UpdateHistoryButton();}}
    }
    private void OnUi(Action action) {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke(action);}catch(InvalidOperationException){ }
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_ready || !_responsiveLayout.IsReady) return;
        const int gap=6,margin=9,headerHeight=60,tabGap=8,productHeight=74;
        int w=ClientSize.Width,h=ClientSize.Height,contentTop=headerHeight+gap;
        int column=Math.Max(1,(w-2*margin-2*gap)/3),usable=column*3+2*gap;
        _responsiveLayout.SetBounds(_toolbar, 0,0,w,headerHeight);
        const int exitWidth=48,exitHeight=44;
        _responsiveLayout.SetBounds(_exit,w-margin-exitWidth,(headerHeight-exitHeight)/2,exitWidth,exitHeight);
        int tabWidth=Math.Max(1,(w-2*margin-144-_tabs.Length*tabGap)/_tabs.Length);
        for(int i=0;i<_tabs.Length;i++)
            _responsiveLayout.SetBounds(_tabs[i], margin+i*(tabWidth+tabGap),0,tabWidth,headerHeight);
        _responsiveLayout.SetBounds(_product, margin,contentTop,usable,productHeight+(_eknAlert.Visible?20:0));
        const int batchWidth=176,valueTop=28,valueHeight=40,nameLeft=202;
        int dateLeft=usable-gap-batchWidth,batchLeft=dateLeft-gap-batchWidth;
        int nameWidth=Math.Max(1,batchLeft-gap-nameLeft);
        int[] px=[gap,batchLeft,dateLeft];int[] pw=[190,batchWidth,batchWidth];
        for(int i=0;i<3;i++) {
            _responsiveLayout.SetBounds(_productLabels[i], px[i]+6,4,pw[i]-6,24);
            _responsiveLayout.SetBounds(_productValues[i], px[i],valueTop,pw[i],valueHeight);
        }
        _responsiveLayout.SetBounds(_productCaption, 208,4,nameWidth-6,24);
        _responsiveLayout.SetBounds(_productName, nameLeft,valueTop,nameWidth,valueHeight);
        _responsiveLayout.SetBounds(_eknAlert, nameLeft+6,_productName.Bottom+2,nameWidth-6,18);
        int statusTop=h-40,journalTop=statusTop-gap-130;
        int mainTop=_product.Bottom+gap,mainHeight=Math.Max(350,journalTop-gap-mainTop);
        int rollWidth=column;
        const int inset=12,dataWidth=124,markerHeight=164;
        const int lineWidth=LineStatusCard.CardWidth+2*inset,lineHeight=2*LineStatusCard.CardHeight+gap+2*inset+3*(6+16+CpuIndicators.PreferredHeight);
        _responsiveLayout.SetBounds(_roll, margin,mainTop,rollWidth,mainHeight-2*gap-markerHeight);
        _responsiveLayout.SetBounds(_pallet, _roll.Right+gap,mainTop,Math.Max(1,usable-rollWidth-lineWidth-2*gap),mainHeight-2*gap-markerHeight);
        _responsiveLayout.SetBounds(_lineStatus, _pallet.Right+gap,mainTop,lineWidth,Math.Min(lineHeight,mainHeight-2*gap-markerHeight));
        _responsiveLayout.SetBounds(_rollPlcGroup, inset,inset,LineStatusCard.CardWidth,LineStatusCard.CardHeight);
        _responsiveLayout.SetBounds(_palletPlcGroup, inset,_rollPlcGroup.Bottom+gap,LineStatusCard.CardWidth,LineStatusCard.CardHeight);
        int plcTop=_palletPlcGroup.Bottom;
        for(int i=0;i<_applicatorCpus.Length;i++){
            _responsiveLayout.SetBounds(_applicatorCpuTitles[i], inset+8,plcTop+6,LineStatusCard.CardWidth-16,16);
            _responsiveLayout.SetBounds(_applicatorCpus[i], inset+8,plcTop+22,LineStatusCard.CardWidth-16,CpuIndicators.PreferredHeight);
            plcTop=_applicatorCpus[i].Bottom;
        }
        int markerTop=mainHeight-gap-markerHeight,previewLeft=inset+dataWidth+inset;
        int rw=Math.Min(Math.Min(474,_roll.Width-previewLeft-inset),(markerTop-inset-gap)*4/3),rh=(int)Math.Round(rw*.75);
        int palletPreviewWidth=Math.Min(738,Math.Min(_pallet.Width-previewLeft-inset,(markerTop-inset-gap)*3/2));
        int palletPreviewHeight=(int)Math.Round(palletPreviewWidth*2d/3);
        _responsiveLayout.SetBounds(_rollPreview, previewLeft,inset,rw,rh);
        _responsiveLayout.SetBounds(_palletPreview, previewLeft,inset,palletPreviewWidth,palletPreviewHeight);
        foreach(var pair in new[]{(_rollTitle,_rollLabels,_rollValues),(_palletTitle,_palletLabels,_palletValues)}) {
            _responsiveLayout.SetBounds(pair.Item1, inset-8,inset,dataWidth+16,36);
            for(int i=0;i<pair.Item2.Length;i++) {
                _responsiveLayout.SetBounds(pair.Item2[i], inset,48+i*48,dataWidth,18);
                _responsiveLayout.SetBounds(pair.Item3[i], inset,pair.Item2[i].Bottom,dataWidth,30);
            }
        }
        int bypassTop=_rollValues[^1].Bottom+gap;
        _responsiveLayout.SetBounds(_rollBypassLabel, inset,bypassTop,dataWidth,16);
        _responsiveLayout.SetBounds(_palletBypassLabel, _rollBypassLabel.Bounds);
        _responsiveLayout.SetBounds(_rollDisabled, inset,_rollBypassLabel.Bottom,dataWidth,52);
        _responsiveLayout.SetBounds(_palletSide1Disabled, inset,_rollDisabled.Top,dataWidth/2,52);
        _responsiveLayout.SetBounds(_palletSide2Disabled, _palletSide1Disabled.Right,_rollDisabled.Top,dataWidth/2,52);
        int templateTop=_rollDisabled.Bottom+gap;
        _responsiveLayout.SetBounds(_palletTemplateLabel, inset,templateTop,dataWidth,16);
        _responsiveLayout.SetBounds(_templateModes[0], inset,templateTop,dataWidth,68);
        _responsiveLayout.SetBounds(_templateModes[1], inset,_palletTemplateLabel.Bottom,dataWidth/2,52);
        _responsiveLayout.SetBounds(_templateModes[2], _templateModes[1].Right,_palletTemplateLabel.Bottom,dataWidth/2,52);
        _responsiveLayout.SetBounds(_templateFiles[0],inset,_templateModes[0].Bottom,dataWidth,25);
        _responsiveLayout.SetBounds(_templateFiles[1],inset,_templateModes[1].Bottom,dataWidth,25);
        _responsiveLayout.SetBounds(_templateFiles[2],inset,_templateFiles[1].Bottom+2,dataWidth,25);
        _responsiveLayout.SetBounds(_markerRow, margin,mainTop+markerTop,usable,markerHeight+gap);
        for(int position=0;position<_markers.Length;position++)_responsiveLayout.SetBounds(_markers[position], position*(column+gap),0,column,markerHeight);
        _responsiveLayout.SetBounds(_journal, margin,journalTop,usable,130);
        _responsiveLayout.SetBounds(_journalTitle, inset,10,usable-2*inset,24);_responsiveLayout.SetBounds(_grid, inset,40,Math.Max(1,usable-2*inset),84);
        _responsiveLayout.SetBounds(_rollRecoveryPanel, 0,0,usable,130);
        _responsiveLayout.SetBounds(_rollRecoveryTitle, 12,4,Math.Max(1,usable-24),24);
        _responsiveLayout.SetBounds(_rollRecoveryMessage, 12,32,Math.Max(1,usable-24),24);
        _responsiveLayout.SetBounds(_retryApplication, 12,64,Math.Max(150,(usable-36)/2),56);
        _responsiveLayout.SetBounds(_manualApplied, 24+(usable-36)/2,64,Math.Max(150,(usable-36)/2),56);
        _responsiveLayout.SetBounds(_status, 0,statusTop,w,40);
        _responsiveLayout.SetBounds(_tabSurface, margin,contentTop,usable,Math.Max(1,statusTop-contentTop-gap));
        var page=_tabSurface.ClientRectangle;
        foreach(var view in new Control[]{_historyPage,_layouts,_articles,_settings,_servicePage})_responsiveLayout.SetBounds(view,0,0,page.Width,page.Height);
        int batchesHeight=Math.Max(1,(page.Height-28)*2/5);
        int historyTop=16+batchesHeight;
        _responsiveLayout.SetBounds(_batches,12,8,Math.Max(1,page.Width-24),batchesHeight);
        _responsiveLayout.SetBounds(_historyHeading,12,historyTop,Math.Max(1,page.Width-578),44);
        _responsiveLayout.SetBounds(_historyPage.RollCount,page.Width-558,historyTop,150,44);
        _responsiveLayout.SetBounds(_historyPage.PreviousProducts,page.Width-400,historyTop,56,44);
        _responsiveLayout.SetBounds(_historyPage.NextProducts,page.Width-336,historyTop,56,44);
        _responsiveLayout.SetBounds(_historyOpen,page.Width-268,historyTop,256,44);
        _responsiveLayout.SetBounds(_historyGrid,12,historyTop+52,Math.Max(1,page.Width-24),Math.Max(1,page.Height-historyTop-64));
        _responsiveLayout.SetBounds(_serviceState, 12,6,Math.Max(1,page.Width-270),40);
        _responsiveLayout.SetBounds(_startService, page.Width-254,6,242,40);
        int serviceToolbarTop=page.Height-52;
        _responsiveLayout.SetBounds(_applicatorJournals, page.Width-630,serviceToolbarTop,240,40);
        _responsiveLayout.SetBounds(_plcExchange, page.Width-378,serviceToolbarTop,202,40);
        _responsiveLayout.SetBounds(_plcDb, page.Width-164,serviceToolbarTop,152,40);
        int serviceLineWidth=(page.Width-24)/2;
        _responsiveLayout.SetBounds(_winderService, 9,52,serviceLineWidth,LineSignalsPanel.ContentHeight);
        _responsiveLayout.SetBounds(_palletizerService, 15+serviceLineWidth,52,serviceLineWidth,LineSignalsPanel.ContentHeight);
        _responsiveLayout.SetBounds(_serviceList, 6,58+LineSignalsPanel.ContentHeight,Math.Max(1,page.Width-12),ServiceEquipmentCard.ContentHeight+6);
        for(int i=0;i<_statusIcons.Length;i++)_responsiveLayout.SetBounds(_statusIcons[i], 12+i*48,0,40,40);
        _responsiveLayout.SetBounds(_clockDisplay, w-268,0,256,40);
        _responsiveLayout.SetBounds(_syncIndicator,204,0,40,40);
        _responsiveLayout.SetBounds(_syncStatusText,254,0,558,40);
        _responsiveLayout.SetBounds(_syncError,824,0,Math.Max(1,_clockDisplay.Left-836),40);
    }
    private void Render() {
        var s=_snapshot;Text=_client.IsFormTest?"PackLabelling — ТЕСТ ФОРМЫ · без оборудования и БД":(s?.Configuration?.LineNumber>0?$"PackLabelling — линия № {s.Configuration.LineNumber}":"PackLabelling — маркировка продукции")+
            (s?.Simulation==true?" · ИМИТАЦИЯ":"")+(!_online?" · Нет связи со службой":"");
        if(!_screenSaver) {
            _tabs[0].Enabled=!_sending;_tabs[ProductionTab].Enabled=_online&&s is not null;
            _tabs[ArticlesTab].Enabled=_online&&s is not null;_tabs[SettingsTab].Enabled=true;
            _rollPreview.Enabled=_palletPreview.Enabled=_online&&_snapshotRevision>=0&&!string.IsNullOrWhiteSpace(s?.Product.Code);
            _startService.Enabled=!ServiceIsRunning()&&!_serviceStarting;
        }
        var batchChanges=_online?s?.BatchChanges??[]:[];
        _batchPrompts.IntersectWith(batchChanges);
        if(!_online||(!_batchChecking&&batchChanges.Length==0))_returnToMarkingAfterBatch=false;
        if(!_screenSaver) {
            _settings.Observe(_online);
            _batches.ObserveBatchRequest(batchChanges.Length>0,_batchChecking,_online&&s?.DatabaseConnected==true);
            UpdateHistoryButton();
        }
        var pending=s?.RollRecoveries?.FirstOrDefault();
        UpdateJournalVisibility();
        if(pending is not null) {
            _rollRecoveryTitle.Text=DisplayNames.Marker(pending.Marker)+" · ОШИБКА ЦИКЛА";
            bool differentRoll=pending.Marker==MarkerId.Roll&&s?.RollAtApplicator is uint actualRoll&&
                uint.TryParse(pending.UnitNumber,out uint savedRoll)&&actualRoll!=savedRoll;
            _rollRecoveryMessage.Text=$"Изделие № {pending.UnitNumber}. Этикетка наклеена?";
            _retryApplication.Text=differentRoll?"ПОВТОРИТЬ ДЛЯ ТЕКУЩЕГО РУЛОНА":"ПОВТОРИТЬ ЦИКЛ";
            _recoveryHints.SetToolTip(_rollRecoveryMessage,$"Попыток: {pending.Attempts} · QR: {pending.QrCode}");

            _manualApplied.Enabled=!_screenSaver&&_online&&!_sending&&s?.DatabaseConnected==true&&s.Configuration?.Blocked!=true&&
                s.Markers.All(m=>!m.Busy&&!m.CanApply)&&s.Marking?.RollAutomaticBusy!=true&&s.Marking?.PalletAutomaticBusy!=true&&
                s.Plcs.Any(p=>p.Role==(pending.Marker==MarkerId.Roll?PlcRole.RollApplicator:pending.Marker==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator)&&p.CanCommand);
            _retryApplication.Enabled=_manualApplied.Enabled;
        }
        UpdateStatusBar(_online&&_snapshotRevision>=0?s:null);
        UpdateMarkingCheckBox(_rollDisabled,MarkerId.Roll,s);
        UpdateMarkingCheckBox(_palletSide1Disabled,MarkerId.PalletSide1,s);
        UpdateMarkingCheckBox(_palletSide2Disabled,MarkerId.PalletSide2,s);
        UpdateEknAlert(s);
        foreach(var marker in _markers) {
            var id=Array.IndexOf(_markers,marker) switch{0=>MarkerId.Roll,1=>MarkerId.PalletSide1,_=>MarkerId.PalletSide2};
            var role=id switch{MarkerId.Roll=>PlcRole.RollApplicator,MarkerId.PalletSide1=>PlcRole.PalletSide1Applicator,_=>PlcRole.PalletSide2Applicator};
            var view=s?.Markers.Single(m=>m.Id==id);
            bool automaticCycle=id==MarkerId.Roll?s?.Marking?.RollAutomaticBusy==true:s?.Marking?.PalletAutomaticBusy==true;
            bool manual=_online&&!_sending&&s is {DatabaseConnected:true}&&s.Configuration?.Blocked!=true&&!automaticCycle;
            var template=_templateModes[(int)id];
            bool choosing=_choosingTemplate.Contains(id);
            bool local=_online&&view?.UseManualTemplate==true;
            template.Checked=local||choosing;
            template.Enabled=!_screenSaver&&manual&&view is {CanChangeTemplate:true}&&!string.IsNullOrWhiteSpace(s?.Product.Code);
            var files=_templateFiles[(int)id];
            files.Visible=local||choosing;
            files.Enabled=template.Enabled;
            if(local&&!choosing&&view?.ManualTemplateFile is {} file) {
                var choice=files.Items.OfType<ManualTemplateChoice>().FirstOrDefault(item=>item.File==file);
                if(choice is null){choice=new(file);files.Items.Add(choice);}
                if(!Equals(files.SelectedItem,choice))files.SelectedItem=choice;
            }
            _deviceNotes.SetToolTip(files,view?.ManualTemplateFile);
            var plc=s?.Plcs.FirstOrDefault(p=>p.Role==role);
            _applicatorCpus[(int)id].SetView(plc,_online,DateTimeOffset.UtcNow);
            marker.SetView(view,manual,_online,plc,s?.Marking?.IsEnabled(id)!=false,automaticCycle,_sending,readOnly:_screenSaver);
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
        RenderPreview(_rollPreview,s,MarkerId.Roll,s.CurrentPrintPreview(UnitKind.Roll));
        var palletPrint=s.CurrentPrintPreview(UnitKind.Pallet);
        _palletPreviewMarker=palletPrint?.Marker??
            (s.Markers.Any(marker=>marker.Id==_palletPreviewMarker&&marker.UseManualTemplate)?_palletPreviewMarker:
                s.Marking?.IsEnabled(MarkerId.PalletSide1)!=false?MarkerId.PalletSide1:MarkerId.PalletSide2);
        RenderPreview(_palletPreview,s,_palletPreviewMarker,palletPrint);
        UpdateJournal();
        var printedRollSync=s.Simulation?null:s.Databases?.LastSynchronizedUtc;
        if(_lastPrintedRollSync!=printedRollSync||!_recentHistory.SequenceEqual(s.History)) {
            _lastPrintedRollSync=printedRollSync;
            _recentHistory=s.History;
            if(_selectedTab==ProductionTab)_=ReadBatchProductsAsync();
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
    private bool CanCheckBatch()=>!_screenSaver&&_online&&!_batchChecking&&!_sending&&
        !IsDisposed&&!Disposing&&IsHandleCreated&&Enabled&&!_stop.IsCancellationRequested;
    private bool HasBatchRequest(BatchChangeRequest request)=>_snapshot?.BatchChanges?.Contains(request)==true;

    private async Task SelectManualBatchAsync(BatchTableRow row,bool fromErp) {
        if(!CanCheckBatch()||row is not {ProductEkn:{} ekn,BatchNumber:{} number,BatchDate:{} date})return;
        _batchChecking=true;
        _batches.ObserveBatchRequest(_snapshot?.BatchChanges is {Length:>0},true,true);
        _batches.ShowBatchProblem(null);
        try {
            var selection=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.SelectManualBatch,ProductEkn:ekn,
                BatchNumber:number.ToString(System.Globalization.CultureInfo.InvariantCulture),BatchDate:date,CurrentErpBatchOnly:fromErp),_stop.Token);
            if(IsDisposed)return;
            ObserveSnapshot(selection.Snapshot);
            if(selection.Accepted)await _batches.RefreshAsync();
            else _batches.ShowBatchProblem(selection.Message);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed)_batches.ShowBatchProblem(ex.Message);}
        finally {
            _batchChecking=false;
            if(!IsDisposed&&!Disposing&&!_stop.IsCancellationRequested)Render();
        }
    }

    private async Task CheckBatchRequestAsync(BatchChangeRequest request) {
        if(!CanCheckBatch()||!HasBatchRequest(request))return;
        _batchChecking=true;
        _batches.ObserveBatchRequest(true,true,true);
        _batches.ShowBatchProblem(null);
        bool refreshBatches=_selectedTab!=ProductionTab;
        try {
            if(refreshBatches) {
                if(_selectedTab==0)_returnToMarkingAfterBatch=true;
                SetTab(ProductionTab);
            }
            var lookup=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.LookupBatchProduct,
                BatchChange:request,CurrentErpBatchOnly:true),_stop.Token);
            if(!IsDisposed)ObserveSnapshot(lookup.Snapshot);
            if(IsDisposed||!_online||!HasBatchRequest(request)||_selectedTab!=ProductionTab)return;
            string mismatch=request.SelectedProductCode.Length>0&&request.SelectedProductCode!=request.LineProductCode?
                $"Линия запрашивает EKN {request.LineProductCode}. Выбран EKN {request.SelectedProductCode}.\n\n":"";
            if(!lookup.Accepted||lookup.BatchProduct is not {} candidate) {
                _batches.ShowBatchProblem(lookup.Message);
                return;
            }
            var product=candidate.Product;
            string? number=null;DateOnly? date=null;
            if(candidate is {Offline:true,CanEditBatch:true}) {
                if(!ReadLocalBatch(candidate,out number,out date))return;
            } else {
                string question=candidate.Offline?"Выбрать локальную партию?":"Выбрать текущую партию?";
                string message=$"{mismatch}{question}{Environment.NewLine}{Environment.NewLine}EKN {product.Code} · партия {product.Batch} · {product.BatchDate:dd.MM.yyyy}";
                if(MessageBox.Show(this,message,"Смена партии",MessageBoxButtons.YesNo,
                    candidate.Offline?MessageBoxIcon.Warning:MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            }
            if(!_online||!HasBatchRequest(request))return;
            var confirmation=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ConfirmBatchProduct,
                BatchChange:request,SelectionToken:candidate.Token,BatchNumber:number,BatchDate:date),_stop.Token);
            if(IsDisposed)return;
            ObserveSnapshot(confirmation.Snapshot);
            if(!confirmation.Accepted) {
                _batches.ShowBatchProblem(confirmation.Message);
                return;
            }
            if(_returnToMarkingAfterBatch&&_snapshot?.BatchChanges is not {Length:>0})
                SetTab(0);
            else refreshBatches=true;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex){if(!IsDisposed)_batches.ShowBatchProblem(ex.Message);}
        finally {
            if(refreshBatches&&_online&&_selectedTab==ProductionTab&&!IsDisposed&&!_stop.IsCancellationRequested)
                await _batches.RefreshAsync();
            _batchChecking=false;
            if(!IsDisposed&&!Disposing&&!_stop.IsCancellationRequested)Render();
        }
    }
    private bool ReadLocalBatch(BatchProductCandidate candidate,out string? number,out DateOnly? date) {
        using var dialog = new LocalBatchForm(candidate.Product);
        bool selected = dialog.ShowDialog(this) == DialogResult.OK;
        number = selected ? dialog.BatchNumber : null;
        date = selected ? dialog.BatchDate : null;
        return selected;
    }
    private void UpdateEknAlert(UiSnapshot? snapshot) {
        var mismatch=_online?snapshot?.BatchChanges?.FirstOrDefault(x=>x.Kind==UnitKind.Roll&&
            !string.Equals(x.LineProductCode.Trim(),x.SelectedProductCode.Trim(),StringComparison.Ordinal)):null;
        var shiftProblem=_online?snapshot?.Problems?.FirstOrDefault(p=>p.Id.StartsWith("batch-shift/",StringComparison.Ordinal)):null;
        _eknAlert.Text=mismatch is null?shiftProblem?.Message??"":$"НАМОТЧИК · EKN не совпадает · линия {mismatch.LineProductCode} · выбран {mismatch.SelectedProductCode}";
        _deviceNotes.SetToolTip(_eknAlert,_eknAlert.Text);
        bool visible=_eknAlert.Text.Length>0;
        if(_eknAlert.Visible!=visible&&_selectedTab==0){_eknAlert.Visible=visible;PerformLayout();}
        else if(_selectedTab!=0)_eknAlert.Visible=visible;
    }
    private void UpdateMarkingCheckBox(MarkingCheckBox box,MarkerId marker,UiSnapshot? snapshot) {
        box.ObserveMode(snapshot?.Marking?.IsEnabled(marker)!=false,snapshot?.Marking?.IsDisablePending(marker)==true);
        box.Enabled=!_screenSaver&&_online&&!box.RequestInFlight;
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
                canReset:s.Configuration?.Blocked!=true);
            _serviceCards[i].SetAlarm(s.ApplicatorAlarms?.FirstOrDefault(a=>a.Marker==(MarkerId)i),_online);
        }
    }
    private void UpdateStatusBar(UiSnapshot? current) {
        string service=_client.IsFormTest?"Тест формы":_online?"Служба запущена":"Нет связи со службой";
        _statusIcons[(int)StatusGlyph.Service].ShowState(_screenSaver?service:service+" · Двойной щелчок — запуск или перезапуск",_online?Theme.Green:Theme.Red);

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
        var export=SynchronizationDisplay.For(simulation?null:sync);
        _syncIndicator.ShowState(export.Text,export.Color);
        _syncStatusText.Text=simulation?"":SynchronizationDisplay.Short(sync);
        _syncStatusText.ForeColor=export.Color;
        _syncStatusText.Visible=_syncStatusText.Text.Length>0;
        _deviceNotes.SetToolTip(_syncStatusText,export.Text);
        if(_commandStatus is {} status&&status.Until<=DateTimeOffset.UtcNow)_commandStatus=null;
        bool recovery=current?.RollRecoveries is {Length:>0};
        string? statusText=_screenSaver&&!_online?"Нет связи со службой":_commandStatus?.Message??(recovery?"Ошибка цикла. Выберите действие.":null)
            ??current?.Problems?.FirstOrDefault(problem=>problem.Id!="local-sql"&&!problem.Id.StartsWith("batch-shift/",StringComparison.Ordinal))?.Message;
        _syncError.Text=statusText??"";
        _syncError.Cursor=recovery?Cursors.Hand:Cursors.Default;
        _syncError.Visible=statusText is not null;
        _deviceNotes.SetToolTip(_syncError,statusText);
        if(current is null||simulation) {
            string state=simulation?"имитация":"нет данных";
            local.ShowState("Локальная база: "+state,Theme.Muted);
            remote.ShowState("БД ERP: "+state,Theme.Muted);
            return;
        }
        if(current.DatabaseConnected)local.ShowState("Локальная база на связи",Theme.Green);
        else if(current.Problems?.Any(problem=>problem.Id=="local-sql")==false)local.ShowState("Проверка локальной базы",Theme.Muted);
        else local.ShowState("Нет связи с локальной базой",Theme.Red);
        if(sync is null) {
            remote.ShowState("БД ERP: нет данных",Theme.Muted);
            return;
        }
        bool connected=sync.ArticleSourceConnected??sync.RemoteConnected;
        remote.ShowState(connected?"БД ERP на связи":"БД ERP: нет связи",connected?Theme.Green:Theme.Red);
    }
    private void UpdateExchangeAge() {
        if(_snapshot is {} snapshot)UpdateService(snapshot);
    }
    private void RenderPreview(LabelPreview control,UiSnapshot snapshot,MarkerId marker,LabelPreviewInfo? info) {
        if(!_online){_selectedTemplates.Clear();control.ShowPreview(null);return;}
        if(info is not null) {
            var image=_client.CachedPreview(info.JobId);
            control.ShowPreview(image,image is null?"Загрузка этикетки…":null);return;
        }
        if(_client.IsFormTest||string.IsNullOrWhiteSpace(snapshot.Product.Code)){control.ShowPreview(null);return;}
        var articleRevision=snapshot.Article?.CachedUtc;
        var selectedMarker=snapshot.Markers.Single(m=>m.Id==marker);
        string? manual=selectedMarker.UseManualTemplate?selectedMarker.ManualTemplateFile:null;
        if(!_selectedTemplates.TryGetValue(marker,out var current)||current.Product!=snapshot.Product||
            current.ArticleRevision!=articleRevision||current.Manual!=manual) {
            _selectedTemplates[marker]=(snapshot.Product,articleRevision,manual,null,"Загрузка макета…");
            _=LoadSelectedTemplateAsync(marker,snapshot.Product,articleRevision,manual);
            current=_selectedTemplates[marker];
        }
        control.ShowPreview(current.Image,current.Error);
    }
    private async Task LoadSelectedTemplateAsync(MarkerId marker,ProductData product,DateTimeOffset? articleRevision,string? manual) {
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
    private void UpdateJournal() {
        if(_snapshot is null)return;long latest=_snapshot.Journal.FirstOrDefault()?.Id??0;if(latest==_journalVersion)return;
        _journalVersion=latest;_rows=_snapshot.Journal;int scroll=Math.Max(0,_grid.FirstDisplayedScrollingRowIndex);_grid.RowCount=_rows.Length;
        if(scroll>0&&scroll<_grid.RowCount)_grid.FirstDisplayedScrollingRowIndex=scroll;_grid.Invalidate();

    }
    private async Task MarkerCommandAsync(MarkerId id,CommandKind kind) {
        if(kind!=CommandKind.PrintAndApply){await SendAsync(kind,id);return;}
        using var dialog = new PrintAndApplyForm(id,id==MarkerId.Roll?_snapshot?.RollAtApplicator:null);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await SendAsync(kind, id, manualUnitNumber: dialog.UnitNumber);
    }
    private async Task ResetServiceApplicatorAsync(MarkerId marker) {
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Reset,marker),_stop.Token);
            if(IsDisposed)return;
            ObserveSnapshot(reply.Snapshot);
            if(!reply.Accepted)ShowNotice(reply.Message);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception) {if(!IsDisposed&&!_stop.IsCancellationRequested)ShowNotice("Нет ответа на сброс.");}
    }
    private async Task SendAsync(CommandKind kind,MarkerId? marker=null,string? productCode=null,UnitKind? unitKind=null,bool? enabled=null,string? plcId=null,string? outputName=null,bool? outputState=null,Guid? jobId=null,string? manualUnitNumber=null,string? previewTemplate=null) {
        if(!_online) {if(kind is CommandKind.Reset or CommandKind.Print or CommandKind.PrintAndApply)ShowNotice("Нет связи со службой оборудования.");return;}
        if(_sending) {if(kind==CommandKind.Reset)ShowNotice("Выполняется предыдущая команда. Повторите сброс после её завершения.");return;}
        _sending=true;Render();
        try {var reply=await _client.SendAsync(new(Guid.NewGuid(),kind,marker,productCode,UnitKind:unitKind,Enabled:enabled,PlcId:plcId,OutputName:outputName,OutputState:outputState,JobId:jobId,ManualUnitNumber:manualUnitNumber,PreviewTemplate:previewTemplate),_stop.Token);
            if(!IsDisposed) {
                ObserveSnapshot(reply.Snapshot);
                if(!reply.Accepted)ShowNotice(reply.Message);
            }}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
        catch(Exception){if(!_stop.IsCancellationRequested&&!IsDisposed)ShowNotice("Связь со службой прервана. Проверьте журнал перед повтором команды.");}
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
            if(!reply.Accepted)ShowNotice((enabled?"Маркировка не включена: ":"Маркировка не отключена: ")+reply.Message);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception){if(!IsDisposed&&!_stop.IsCancellationRequested)ShowNotice("Переключение не подтверждено: нет ответа службы. Проверьте состояние и журнал перед повтором.");}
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
        for(int position=0;position<_markers.Length;position++)if(_markers[position].Left!=position*(_markers[0].Width+6))throw new InvalidOperationException("Applicator cards must follow the fixed production order.");
        if(_roll.Width!=_markers[0].Width||_roll.Left!=_markerRow.Left+_markers[0].Left)
            throw new InvalidOperationException("The roll label and marker cards must align.");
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
        if(_toolbar.Controls.Count!=_tabs.Length+1||_exit.Parent!=_toolbar||_exit.Right!=_toolbar.Width-9||_exit.Text!="×"||
            _exit.Left-_tabs[^1].Right<8||_exit.BackColor.R<=_exit.BackColor.B)
            throw new InvalidOperationException("The exit button must fit to the right of the navigation tabs.");
        LayoutAudit.Check(_toolbar);
        LayoutAudit.Check(_status);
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
            var attempt=new PrintSyncAttempt(DateTimeOffset.UtcNow,0,0,0,"Ошибка передачи");
            UpdateStatusBar(baseline with {Simulation=false,DatabaseConnected=true,Databases=new(false,37,null,"Ошибка передачи",true,attempt)});
            if(_syncIndicator.AccessibleDescription?.Contains("К синхронизации: 37")!=true||
                !_syncIndicator.AccessibleDescription.Contains("Ошибка передачи")||remote.AccessibleDescription!="БД ERP на связи"||
                !_syncStatusText.Visible||!_syncStatusText.Text.Contains("К синхронизации: 37",StringComparison.Ordinal))
                throw new InvalidOperationException("Database connectivity and the last synchronization result were not displayed independently.");
            UpdateStatusBar(null);
            if(_syncError.Visible||_syncStatusText.Visible||remote.AccessibleDescription!="БД ERP: нет данных")
                throw new InvalidOperationException("The status bar retained stale synchronization details.");
            UpdateStatusBar(baseline);
        }
        LineStatusCard.CheckRequestDisplay();
        SignalLamp.CheckStates();
        await CheckMarkingSwitchesAsync();
        await CheckRollPrintPreviewAsync();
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
                    if(!_historyGrid.Columns.Contains("QR")||_historyPage.RollCount.Right>_historyPage.PreviousProducts.Left)
                        throw new InvalidOperationException("The product QR column or batch roll count is missing or clipped.");
                    if(_client.IsFormTest){
                        await _batches.CheckAsync();LayoutAudit.Check(_historyPage);
                        using(var batchesImage=RenderLayout())batchesImage.Save(screenshot+".batches.png",System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                if(tab==LayoutsTab)_layouts.CheckLayout();
                if(tab==ArticlesTab){await _articles.CheckEditingAsync();_articles.CheckLayout();}
                if(tab==SettingsTab) {
                    if(_client.IsFormTest)await _settings.CheckDatabaseStatusAsync();
                    _settings.CheckLayout();
                }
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
                using var previewTest = new LabelPreviewForm(_client);
                previewTest.ClientSize = requestedSize;
                previewTest.Show(this);
                var preview = previewTest.Preview;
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
    private async Task CheckRollPrintPreviewAsync() {
        if(!_client.IsFormTest||_snapshot is null)return;
        var previous=_snapshot.CurrentPrintPreview(UnitKind.Roll)?.JobId;
        await MarkerCommandAsync(MarkerId.Roll,CommandKind.Print);
        var current=_snapshot?.CurrentPrintPreview(UnitKind.Roll);
        if(current is null||current.JobId==previous)throw new InvalidOperationException("Manual printing did not publish a new roll preview.");
        await _client.GetPreviewAsync(current.JobId,_stop.Token);
        var wait=Stopwatch.StartNew();
        while(_rollPreview.Preview?.Info.JobId!=current.JobId&&wait.Elapsed<TimeSpan.FromSeconds(2))
            await Task.Delay(20,_stop.Token);
        if(_rollPreview.Preview is not {Png:{} png} image||image.Info.JobId!=current.JobId||LabelIdentity.Hash(png)!=current.PngSha256)
            throw new InvalidOperationException("The roll panel did not display the archived manual print.");
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_recoveryHints.Dispose();_deviceNotes.Dispose();_stop.Cancel();_clock.Stop();_client?.Dispose();base.OnFormClosed(e);}
    protected override void Dispose(bool disposing){if(disposing){_labelActions.Dispose();_localDatabaseActions.Dispose();_clock.Dispose();_stop.Cancel();_client?.Dispose();}base.Dispose(disposing);if(disposing)_applicationIcon?.Dispose();}
}








