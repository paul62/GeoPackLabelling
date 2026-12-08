using System.Diagnostics;
using System.Text.Json;
using ServiceController = System.ServiceProcess.ServiceController;
using ServiceControllerStatus = System.ServiceProcess.ServiceControllerStatus;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed partial class AdministratorSettingsPanel:UserControl {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private EquipmentClient _client = null!;
    private CancellationToken _stop;
    private Func<UiSnapshot?> _snapshot = null!;
    private readonly WindowsRegistrySettings _registry=new();
    private ApplicationSettingsEditor? _model;
    private RegisteredApplicationSettings? _loaded;
    private bool _busy,_populating,_online,_activated,_restarting,_restartAgain,_readingPrinters;
    private const string ServiceName="PackLabelling.Equipment";
    private const string NoServiceReply="Служба не ответила после запуска.";
    private const string LayoutsTab="Макеты";
    private string? _pendingServiceConfirmation;
    private readonly ToolTip _databaseStatusTip=new();
    private DatabaseConnectionChecks? _databaseChecks;
    private bool _checkingDatabases,_databaseChecksFromClient,_reconciling,_layoutsOpening;
    private long _nextDatabaseCheck;
    private string[] _queues=[];
    private readonly string _serviceDirectory=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service"));
    private readonly List<(ApplicationSettingRow Definition,Control Input)> _inputs=[];
    private ApplicationSettingRow? _selected;
    private string[] _templates=[];
    private bool Administrator=>_client.IsFormTest||WindowsRegistrySettings.IsAdministrator;
    internal event Action? EditRequested;
    public AdministratorSettingsPanel() => InitializeComponent();

    internal void Connect(EquipmentClient client, CancellationToken stop, Func<UiSnapshot?> snapshot)
    {
        _client = client;
        _stop = stop;
        _snapshot = snapshot;
        _fixedKey.SelectedIndex = 0;
        _responsiveLayout.Start(
            (_title, new Rectangle(16, 8, 360, 36)),
            (_visual, new Rectangle(16, 550, 228, 56)),
            (_editSettings, new Rectangle(16, 550, 228, 56)),
            (_sqlEditor, new Rectangle(16, 550, 228, 56)),
            (_reconcileRolls, new Rectangle(16, 550, 228, 56)),
            (_settingsTabs, new Rectangle(16, 668, 1288, 54)),
            (_sectionTabs, new Rectangle(16, 614, 1288, 54)),
            (_blowHost, new Rectangle(16, 50, 1288, 33)),
            (_fieldHost, new Rectangle(16, 56, 1288, 386)),
            (_key, new Rectangle(16, 450, 560, 40)),
            (_fixedKey, new Rectangle(16, 450, 560, 40)),
            (_add, new Rectangle(252, 550, 228, 56)),
            (_remove, new Rectangle(488, 550, 228, 56)),
            (_message, new Rectangle(16, 506, 1288, 38)),
            (_databaseStatus, new Rectangle(16, 49, 1288, 48)),
            (_reload, new Rectangle(840, 550, 228, 56)),
            (_save, new Rectangle(1076, 550, 228, 56)),
            (_blowTemplate, new Rectangle(0, 0, 318, 32)),
            (_timingCaption, new Rectangle(330, 0, 226, 32)),
            (_blowDuration, new Rectangle(562, 0, 150, 32)));
        PerformLayout();
        Disposed+=(_,_)=>_databaseStatusTip.Dispose();
        _settingsTabs.Selecting+=(_,e)=>{if(!_populating&&!CommitFields())e.Cancel=true;};
        _sectionTabs.Selecting+=(_,e)=>{if(!_populating&&!CommitFields())e.Cancel=true;};
        _settingsTabs.DrawItem+=DrawNavigationTab;
        _sectionTabs.DrawItem+=DrawNavigationTab;
        _settingsTabs.SelectedIndexChanged+=(_,_)=>SettingsTabChanged();
        _sectionTabs.SelectedIndexChanged+=(_,_)=>PopulateRows();
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        _editSettings.Click+=(_,_)=>EditRequested?.Invoke();
        _reconcileRolls.Click+=async(_,_)=>await ReconcileRollsAsync();
        _sqlEditor.Click+=(_,_)=>OpenSqlEditor();
        _blowTemplate.SelectedIndexChanged+=(_,_)=>{
            if(_model is not null&&_blowTemplate.SelectedItem is string file){
                bool previous=_populating;_populating=true;
                try{_blowDuration.Value=MxlDataProfiles.BlowAfterSensorMs(_model.Build().Application,file);}
                finally{_populating=previous;}
            }
        };
        _blowDuration.ValueChanged+=(_,_)=>{
            if(_populating||_model is null||_blowTemplate.SelectedItem is not string file)return;
            var durations=_model.Build().Application.MxlTemplateBlowAfterSensorMs;
            durations[MxlDataProfiles.TemplateKey(file)]=(int)_blowDuration.Value;
            _model.ImportBlowDurations(durations);
        };
        _visual.Click+=(_,_)=>EditVisualBindings();
        _add.Click+=(_,_)=>{try{if(Administrator&&_model is not null&&CommitFields()&&_selected is {} row){_model.Add(row,_fixedKey.Visible?_fixedKey.Text:_key.Text);_key.Clear();PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        _remove.Click+=(_,_)=>{try{if(Administrator&&_model is not null&&CommitFields()&&_selected is {} row){_model.Delete(row);PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        UpdateEnabled();
    }
    private static void DrawNavigationTab(object? sender,DrawItemEventArgs e) {
        if(sender is not TabControl tabs||e.Index<0||e.Index>=tabs.TabCount)return;
        bool selected=e.Index==tabs.SelectedIndex;
        using var fill=new SolidBrush(Theme.NavigationFill(selected));
        e.Graphics.FillRectangle(fill,e.Bounds);
        TextRenderer.DrawText(e.Graphics,tabs.TabPages[e.Index].Text,tabs.Font,Rectangle.Inflate(e.Bounds,-4,0),
            !tabs.Enabled?Color.Silver:selected?Theme.Ink:Color.White,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        if(selected&&tabs.Focused)e.DrawFocusRectangle();
    }
    private void SettingsTabChanged() {
        if(_populating)return;
        PopulateGroupChoices();
        OpenLayoutsOnEntry();
    }
    private void OpenLayoutsOnEntry() {
        if(_settingsTabs.SelectedTab?.Text!=LayoutsTab||_layoutsOpening||!IsHandleCreated||_client.IsFormTest)return;
        _layoutsOpening=true;
        BeginInvoke(new Action(()=>{
            try {
                if(Visible&&!_stop.IsCancellationRequested&&_settingsTabs.SelectedTab?.Text==LayoutsTab)
                    EditVisualBindings();
            } finally {_layoutsOpening=false;}
        }));
    }
    private void UpdateQrContext() {
        if(_model is null)return;var snapshot=_snapshot();
        var unit=snapshot?.Roll?.Product.Code==snapshot?.Product.Code?snapshot?.Roll:snapshot?.Pallet?.Product.Code==snapshot?.Product.Code?snapshot?.Pallet:null;
        _model.QrFields=unit?.LabelFields;
    }
    private void RefreshDerivedQr() {
        if(_model is null||_populating||IsDisposed)return;
        foreach(var (definition,input) in _inputs) {
            if(definition.Path[^1]!="qrRandomLength")continue;
            UpdateQrContext();
            string value=_model.Value(definition);
            if(input.Text!=value)input.Text=value;
        }
    }
    private bool CommitFields() {
        if(!Administrator||_model is null)return true;
        foreach(var (definition,input) in _inputs) {
            if(definition.ReadOnly||definition.Map)continue;
            string saved=_model.Value(definition);
            if(input.Text==saved)continue;
            try {
                _model.Set(definition,input.Text);
            } catch(Exception ex){Notice(ex.Message,true);input.Focus();return false;}
        }
        RefreshDerivedQr();
        return true;
    }
    public void Observe(bool online) {
        if(_online!=online)_nextDatabaseCheck=0;
        _online=online;
        if(online&&_pendingServiceConfirmation is {} completed) {
            _pendingServiceConfirmation=null;
            if(_message.Text=="Сохранено. "+NoServiceReply)Notice(completed);
        }
        if(!Visible)return;
        UpdateSectionActions();
        if(!Administrator)RenderDatabaseStatus();
        RefreshDerivedQr();
        RefreshDatabaseStatus();
    }
    private void RefreshDatabaseStatus() {
        if(!Visible||!_databaseStatus.Visible||_checkingDatabases||_busy||_restarting||
            _loaded is null||!Administrator||_stop.IsCancellationRequested||Environment.TickCount64<_nextDatabaseCheck)return;
        _=CheckDatabasesAsync(_loaded);
    }
    private async Task CheckDatabasesAsync(RegisteredApplicationSettings settings) {
        _checkingDatabases=true;
        bool serviceOnline=_online;
        try {
            DatabaseConnectionChecks? checks=null;
            if(_client.IsFormTest)checks=new(new(true),new(false,"Не удалось войти в SQL Server."));
            else if(serviceOnline)try {checks=await _client.CheckDatabaseConnectionsAsync(_stop);}
            catch(Exception ex) when(!_stop.IsCancellationRequested&&ex is (IOException or TimeoutException or OperationCanceledException or InvalidDataException)) {}
            bool fromClient=checks is null;
            checks??=await SqlConnectionDiagnostics.CheckConnectionsAsync(
                ()=>settings.LocalDatabase.Build(),()=>settings.RemoteDatabase.Build(allowEmpty:true),_stop,settings.Application.StationId);
            if(!ReferenceEquals(settings,_loaded)||serviceOnline!=_online||_restarting||IsDisposed)return;
            _databaseChecks=checks;
            _databaseChecksFromClient=fromClient;
            _nextDatabaseCheck=Environment.TickCount64+5000;
            RenderDatabaseStatus();
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) {
            if(!ReferenceEquals(settings,_loaded)||_stop.IsCancellationRequested||IsDisposed)return;
            _databaseChecks=new(new(false,ex.Message),new(false,ex.Message));
            _nextDatabaseCheck=Environment.TickCount64+5000;
            RenderDatabaseStatus();
        } finally {_checkingDatabases=false;}
    }
    private void RenderDatabaseStatus() {
        bool local=_sectionTabs.SelectedTab?.Text=="Локальная SQL-база";
        bool shown=local||_sectionTabs.SelectedTab?.Text=="Удалённая SQL-база";
        UpdateSectionActions();
        if(_databaseStatus.Visible!=shown) {
            _databaseStatus.Visible=shown;
            PerformLayout();
        }
        if(!shown)return;
        var check=local?_databaseChecks?.Local:_databaseChecks?.Remote;
        if(!Administrator) {
            var snapshot=_snapshot();
            check=!_online||snapshot is null?new(false,"Служба недоступна."):
                local?new(snapshot.DatabaseConnected,snapshot.DatabaseConnected?null:snapshot.LocalDatabaseError??"Локальная база не готова."):
                snapshot.Databases is {} sync?new(sync.ArticleSourceConnected??sync.RemoteConnected,sync.Error):new(false,"Подключение не настроено.");
        }
        string? auth=local?_loaded?.LocalDatabase.Authentication:_loaded?.RemoteDatabase.Authentication;
        string account=_databaseChecksFromClient&&auth=="Windows"?" (текущий пользователь)":"";
        _databaseStatus.Text=check switch {
            null=>"Проверка подключения…",
            {Connected:true}=>"Connected"+account,
            _=>"Error"+account+" — "+(check.Error??"Нет подключения.")
        };
        _databaseStatus.ForeColor=check is null?Theme.Ink:check.Connected?Theme.Green:Theme.Red;
        _databaseStatusTip.SetToolTip(_databaseStatus,_databaseStatus.Text);
    }
    public async Task ActivateAsync() {
        if(!_activated)await LoadAsync();
        RefreshDerivedQr();
        OpenLayoutsOnEntry();
    }
    private async Task LoadAsync() {
        if(_busy)return;_busy=true;UpdateEnabled();
        try {
            bool admin=Administrator;
            RegisteredApplicationSettings? registered=_client.IsFormTest?null:admin?_registry.Read():WindowsRegistrySettings.ReadPublic();
            string path=Path.Combine(_serviceDirectory,"appsettings.json");
            if(admin) {
                string protectedPath=Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json");
                if(File.Exists(protectedPath))path=protectedPath;
            }
            var fallback=registered is not null?null:_client.IsFormTest?FormSettings():File.Exists(path)?
                JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(path,_stop),WireJson.Options):null;
            _loaded=registered??RegisteredApplicationSettings.From(fallback??new EquipmentOptions());
            if(!admin)_loaded=_loaded.ReadOnlyView();
            if(_client.IsFormTest&&_loaded.Application.Plcs.Count==0)throw new InvalidDataException("Для проверки формы нужен полный комплект приложения.");
            if(admin&&!_client.IsFormTest&&registered is null&&_registry.Read(pending:true) is {} pending)_loaded=pending;
            if(admin&&registered is null&&_online) {
                try {
                    var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.GetEquipmentSettings),_stop);
                    if(reply.Accepted&&reply.EquipmentSettings is {} saved)LocalConfigurationRecovery.ImportAddresses(_loaded.Application,saved.Values);
                } catch(Exception ex) when(!_stop.IsCancellationRequested&&ex is IOException or TimeoutException or OperationCanceledException) {}
            }
            try {
                if(admin&&!_client.IsFormTest)TemplateStorage.PrepareShared(_loaded.Application,_serviceDirectory);
                LoadProfiles(_loaded.Application);
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) {}
            foreach(var plc in _loaded.Application.Plcs)plc.PollMs=100;
            ClearFields();_model=new(_loaded){PrinterNames=_queues};
            try {DiscoverTemplates();}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){_templates=[];}
            _model.TemplateNames=_templates;
            _databaseChecks=null;_nextDatabaseCheck=0;
            PopulateSections();_activated=true;Notice("");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
        RefreshDatabaseStatus();
        if(Administrator&&_model is not null&&!IsDisposed&&!_stop.IsCancellationRequested)await PrintersAsync();
    }
    private void LoadProfiles(EquipmentOptions options) {
        var paths=options.Markers.Select(m=>m.MxlProfileFile).Concat(options.ErpArticles.Templates.Values.SelectMany(t=>new[]{t.RollProfile,t.PalletProfile})).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct();
        string root=TemplateStorage.Resolve(options,_serviceDirectory)+Path.DirectorySeparatorChar;
        foreach(string file in paths) {
            if(options.MxlProfiles.ContainsKey(file))continue;
            string path=Path.GetFullPath(Path.Combine(root,file));if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!File.Exists(path)||new FileInfo(path).Length>65536)continue;
            var profile=JsonSerializer.Deserialize<LabelProfile>(File.ReadAllText(path),WireJson.Options);if(profile is not null)options.MxlProfiles[file]=JsonSerializer.Serialize(profile,WireJson.Options);
        }
    }
    private static EquipmentOptions FormSettings() {
        var options=new EquipmentOptions{Simulation=false,StationId="form-check"};
        foreach(var role in new[]{PlcRole.RollLine,PlcRole.PalletLine,PlcRole.RollApplicator,PlcRole.PalletSide1Applicator,PlcRole.PalletSide2Applicator})options.Plcs.Add(new(){Id=role.ToString(),Role=role});
        foreach(var id in Enum.GetValues<MarkerId>())options.Markers.Add(new(){Id=id,ApplicatorPlcId=(id==MarkerId.Roll?PlcRole.RollApplicator:id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator).ToString(),TemplateFile="form.mxl",MxlProfileFile="form.json",Transport="Tcp"});
        return options;
    }
    private void DiscoverTemplates() {
        if(_model is null)return;if(_client.IsFormTest){_templates=["Roll/roll.mxl","Pallet/pallet.mxl"];return;}string root=TemplateStorage.Resolve(_model.Build().Application,_serviceDirectory);
        _templates=Directory.Exists(root)?Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8}).Take(4000).Where(p=>Path.GetExtension(p).Equals(".mxl",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(p).Equals(".prn",StringComparison.OrdinalIgnoreCase)).Take(1000).Select(p=>Path.GetRelativePath(root,p)).ToArray():[];
    }
    private static string Category(string group) => group switch {
        "Локальная SQL-база" or "Удалённая SQL-база"=>"Базы данных",
        "1С и привязки" or "Логистический код" or "Смена партии и смены"=>"1С",
        "Цикл аппликатора" or "Опрос устройств"=>"ПЛК",
        _ when group.StartsWith("ПЛК: ",StringComparison.Ordinal)=>"ПЛК",
        _ when group.StartsWith("Принтер: ",StringComparison.Ordinal)=>"Печать",
        _ when group.StartsWith("Профиль MXL: ",StringComparison.Ordinal)=>LayoutsTab,
        _=>"Общие"
    };
    private IEnumerable<ApplicationSettingRow> VisibleRows() => _model!.Rows().Where(row=>
        row.Path[0]!="profiles"&&
        !(row.Path.Length>2&&row.Path[1]=="markers"&&row.Path[^1] is ("templateFile" or "mxlProfileFile"))&&
        !(row.Path.Length>2&&row.Path[1]=="erpArticles"&&row.Path[2]=="templates"));
    private void PopulateSections(string? selected=null) {
        if(_model is null)return;
        bool layouts=selected is null&&_settingsTabs.SelectedTab?.Text==LayoutsTab;
        selected??=_sectionTabs.SelectedTab?.Text;
        if(_settingsTabs.TabPages.Count==0)
            foreach(string name in new[]{"Общие","Базы данных","ПЛК","Печать","1С",LayoutsTab})_settingsTabs.TabPages.Add(name);
        if(layouts)PopulateGroupChoices();
        else SelectSection(string.IsNullOrEmpty(selected)?"Общие настройки":selected);
    }
    private void SelectSection(string group) {
        if(!CommitFields())return;
        _populating=true;
        try {_settingsTabs.SelectedTab=_settingsTabs.TabPages.Cast<TabPage>().Single(t=>t.Text==Category(group));}
        finally {_populating=false;}
        PopulateGroupChoices(group);
    }
    private void PopulateGroupChoices(string? selected=null) {
        if(_model is null||_settingsTabs.SelectedTab is not {} tab||_populating)return;
        if(!CommitFields())return;
        _populating=true;
        try {
            foreach(var page in _sectionTabs.TabPages.Cast<TabPage>().ToArray()) {
                _sectionTabs.TabPages.Remove(page);
                page.Dispose();
            }
            var groups=VisibleRows().Select(r=>r.Group).Distinct().Where(g=>Category(g)==tab.Text).ToArray();
            foreach(string group in groups)_sectionTabs.TabPages.Add(new TabPage(group){ToolTipText=group});
            _sectionTabs.SelectedIndex=groups.Length==0?-1:Math.Max(0,Array.IndexOf(groups,selected));
            _sectionTabs.Visible=groups.Length>1;
        } finally{_populating=false;}
        PopulateRows();
    }
    private void ClearFields() {
        foreach(Control child in _fields.Controls.Cast<Control>().ToArray())child.Dispose();
        _fields.RowStyles.Clear();
        _fields.RowCount=0;
        _inputs.Clear();
        _selected=null;
    }
    private void PopulateRows(bool preserveScroll=false) {
        if(_model is null||_populating||IsDisposed||_stop.IsCancellationRequested)return;
        Point offset=preserveScroll?_fieldHost.AutoScrollPosition:Point.Empty;
        var focused=preserveScroll?_inputs.FirstOrDefault(pair=>pair.Input.Focused).Definition?.Path:null;
        _populating=true;_fields.SuspendLayout();
        try {
            ClearFields();
            _fieldHost.AutoScrollPosition=Point.Empty;
            UpdateQrContext();
            foreach(var row in VisibleRows().Where(r=>r.Group==_sectionTabs.SelectedTab?.Text)) {
                int fieldIndex=_inputs.Count;
                int gridRow=fieldIndex/2;
                int labelColumn=fieldIndex%2==0?0:3;
                if(gridRow==_fields.RowCount) {
                    _fields.RowCount++;
                    _fields.RowStyles.Add(new(SizeType.Absolute,42));
                }
                var caption=Theme.Label(row.Caption,17);
                caption.Dock=DockStyle.Fill;
                caption.TextAlign=ContentAlignment.MiddleRight;
                caption.Margin=new(4,0,8,0);
                string value=_model.Value(row);
                Control input;
                if(Administrator&&!row.ReadOnly&&!row.Map&&!row.Secret&&row.Choices is {Length:>0} choices) {
                    var list=new ComboBox{DropDownStyle=row.AllowCustom?ComboBoxStyle.DropDown:ComboBoxStyle.DropDownList,
                        MaxDropDownItems=10};
                    SetChoices(list,choices,value);
                    input=list;
                } else {
                    input=new TextBox{Text=value,ReadOnly=!Administrator||row.ReadOnly||row.Map,UseSystemPasswordChar=row.Secret};
                }
                input.Font=Theme.ActionFont;
                input.AccessibleName=row.Caption;
                input.TabIndex=fieldIndex;
                input.Anchor=AnchorStyles.Left|AnchorStyles.Right;
                input.Margin=new(0,4,4,4);
                input.Enter+=(_,_)=>{_selected=row;UpdateBindingControls();};
                caption.Click+=(_,_)=>input.Focus();
                _fields.Controls.Add(caption,labelColumn,gridRow);
                _fields.Controls.Add(input,labelColumn+1,gridRow);
                _inputs.Add((row,input));
            }
            if(_inputs.Count>0)_selected=_inputs[0].Definition;
        } finally{_fields.ResumeLayout(true);_populating=false;UpdateBindingControls();}
        if(focused is not null)_inputs.FirstOrDefault(pair=>pair.Definition.Path.SequenceEqual(focused)).Input?.Focus();
        if(preserveScroll)_fieldHost.AutoScrollPosition=new(-offset.X,-offset.Y);
        RenderDatabaseStatus();
        RefreshDatabaseStatus();
    }
    private static void SetChoices(ComboBox list,string[] choices,string value) {
        list.BeginUpdate();
        try {
            list.Items.Clear();
            list.Items.AddRange(choices.Distinct(StringComparer.Ordinal).Cast<object>().ToArray());
            if(list.DropDownStyle==ComboBoxStyle.DropDownList) {
                if(!list.Items.Contains(value))list.Items.Add(value);
                list.SelectedItem=value;
            } else list.Text=value;
        } finally {list.EndUpdate();}
    }
    private void UpdateBindingControls() {
        var row=_selected;bool fixedKey=row?.Map==true&&row.Path[^1]=="unitBindings";
        bool add=Administrator&&row?.Map==true;
        bool profile=row?.Path[0]=="profiles"&&!row.Path.Skip(2).Any(p=>p is "jobBindings" or "barcodes" or "namedTextFields" or "computedFields");
        bool remove=Administrator&&(profile||row is {ReadOnly:false}&&row.Path.Any(p=>p is "templates" or "unitBindings" or "jobBindings" or "barcodes" or "namedTextFields" or "computedFields"));
        _fixedKey.Visible=Administrator&&fixedKey;_key.Visible=add&&!fixedKey;
        _remove.Text=profile?"Удалить профиль":"Удалить привязку";
        _add.Visible=add;_remove.Visible=remove;
        _add.Enabled=_remove.Enabled=!_busy&&Administrator;
        bool layouts=_settingsTabs.SelectedTab?.Text==LayoutsTab;
        _visual.Visible=layouts;
        _visual.Text=Administrator?"Редактор привязок":"Просмотр и печать";
        _visual.Enabled=!_busy&&_model is not null;
        if(_blowHost is not null)_blowHost.Visible=layouts&&Administrator;
        _blowDuration.Enabled=Administrator&&!_busy;
        if(layouts){
            string? selected=_blowTemplate.SelectedItem as string;
            var files=_templates.Where(t=>Path.GetExtension(t).Equals(".mxl",StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if(!_blowTemplate.Items.Cast<string>().SequenceEqual(files)){
                _blowTemplate.Items.Clear();_blowTemplate.Items.AddRange(files);
                if(files.Length>0)_blowTemplate.SelectedItem=files.Contains(selected)?selected:files[0];
            }
            _blowDuration.Enabled=Administrator&&!_busy&&files.Length>0;
        }
        PerformLayout();
    }
    private void EditVisualBindings() {
        if(_busy||_model is null||!CommitFields())return;
        try {
            var options=_model.Build().Application;
            string root=TemplateStorage.Resolve(options,_serviceDirectory);
            string file=_blowTemplate.SelectedItem as string??_templates.FirstOrDefault(t=>Path.GetExtension(t).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidDataException("Поместите макет MXL в папку Roll или Pallet.");
            var info=new FileInfo(Path.Combine(root,file));
            if(info.Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
            using var editor=new MxlBindingsForm(File.ReadAllBytes(info.FullName),null,_client,MarkerId.Roll,file,
                shared:true,preview:true,templateFile:file,options:options,templateRoot:root,
                saveBlowDurations:Administrator?_model.ImportBlowDurations:null,saveAliases:Administrator?_model.ImportFieldAliases:null,
                readOnly:!Administrator,saveWindowsMedia:Administrator?_model.ImportWindowsMedia:null);
            editor.ShowDialog(this);
            if(_blowTemplate.SelectedItem is string active)_blowDuration.Value=MxlDataProfiles.BlowAfterSensorMs(_model.Build().Application,active);
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    internal void OpenTemplateEditor(string file,MarkerId marker,ArticlePreviewData? data,IWin32Window owner) {
        var options=_model?.Build().Application??(Administrator?_registry.Read():WindowsRegistrySettings.ReadPublic())?.Application
            ??throw new InvalidDataException("Настройки макетов недоступны.");
        string root=TemplateStorage.Resolve(options,_serviceDirectory);
        string path=Path.Combine(root,MxlDataProfiles.TemplateKey(file));
        if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
        using var editor=new MxlBindingsForm(File.ReadAllBytes(path),data?.ProfileJson,_client,marker,file,
            shared:true,data:data,preview:true,templateFile:file,options:options,templateRoot:root,
            saveBlowDurations:Administrator&&_model is not null?_model.ImportBlowDurations:null,
            saveAliases:Administrator&&_model is not null?_model.ImportFieldAliases:null,readOnly:!Administrator,
            saveWindowsMedia:Administrator&&_model is not null?_model.ImportWindowsMedia:null);
        editor.ShowDialog(owner);
    }
    private void UpdateEnabled() {
        if(IsDisposed||_stop.IsCancellationRequested)return;
        bool editable=Administrator&&!_busy;
        _title.Text=Administrator?"Настройки администратора":"Настройки";
        _save.Visible=Administrator;
        _save.Enabled=editable&&_model is not null;
        _reload.Enabled=_fieldHost.Enabled=_settingsTabs.Enabled=_sectionTabs.Enabled=!_busy;
        UpdateBindingControls();
        UpdateSectionActions();
    }
    private void UpdateSectionActions() {
        _editSettings.Visible=!Administrator&&_settingsTabs.SelectedTab?.Text!=LayoutsTab;
        _sqlEditor.Visible=Administrator&&_sectionTabs.SelectedTab?.Text=="Локальная SQL-база";
        _sqlEditor.Enabled=!_busy&&_loaded is not null;
        _reconcileRolls.Visible=Administrator&&_sectionTabs.SelectedTab?.Text=="Удалённая SQL-база";
        _reconcileRolls.Enabled=_online&&!_busy&&!_reconciling;
    }
    private void OpenSqlEditor() {
        if(!Administrator||_busy||_loaded is null)return;
        try {
            using var editor=new LocalSqlEditorForm();
            editor.Connect(_loaded.LocalDatabase.Build());
            editor.ShowDialog(this);
            _nextDatabaseCheck=0;
            RefreshDatabaseStatus();
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    private async Task ReconcileRollsAsync() {
        if(!Administrator||!_online||_reconciling)return;
        using var picker=new PrintedRollBatchForm();
        picker.Connect(_client,_stop);
        if(picker.ShowDialog(this)!=DialogResult.OK||picker.SelectedBatch is not {} batch)return;
        _reconciling=true;
        UpdateSectionActions();
        Notice("Сверка партии…");
        try {
            var result=await _client.ReconcilePrintedRollsAsync(batch,_stop);
            Notice($"Партия {batch.Number} · добавлено {result.Added}.");
            if(!IsDisposed&&!_stop.IsCancellationRequested)
                MessageBox.Show(this,$"Локально: {result.Local}\nУже в базе: {result.AlreadyRecorded}\nДобавлено: {result.Added}\nТолько в удалённой БД: {result.RemoteOnly}\nБез QR: {result.WithoutQr}\nКонфликты QR: {result.Conflicts}",
                    $"Сверка партии {batch.Number}",MessageBoxButtons.OK,result.Conflicts>0?MessageBoxIcon.Warning:MessageBoxIcon.Information);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) {
            Notice(ex is OperationCanceledException?"Истекло время сверки партии.":ex.Message,true);
        } finally {_reconciling=false;UpdateSectionActions();}
    }
    private void Notice(string text,bool error=false){if(IsDisposed||_stop.IsCancellationRequested)return;_message.Text=text;_message.ForeColor=error?Theme.Red:Theme.Ink;}
    private async Task PrintersAsync() {
        if(_readingPrinters||!Administrator)return;
        _readingPrinters=true;
        try {
            if(_online) {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),_stop);
                if(reply.Accepted&&reply.WindowsPrinters is {} printers)_queues=printers.Names;
            } else if(!_client.IsFormTest) {
                _queues=await Task.Run(()=>System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().ToArray(),_stop);
            }
            if(IsDisposed||_model is null)return;
            _model.PrinterNames=_queues;
            foreach(var (definition,input) in _inputs)
                if(definition.Path[^1]=="windowsPrinterName"&&input is ComboBox list)SetChoices(list,["",.._queues],list.Text);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception){}
        finally{_readingPrinters=false;}
    }
    private async Task SaveAsync() {
        if(_busy||!Administrator||_model is null||_loaded is null||!CommitFields())return;
        _busy=true;UpdateEnabled();
        try {
            var value=_model.Build();
            value.Application.Simulation=false;
            value.UseSavedDeviceAddresses=false;
            if(_client.IsFormTest){_loaded=value;Notice("Сохранено.");return;}
            if(value.Application.StationId is "station-unconfigured" or "REPLACE_WITH_UNIQUE_PC_ID" or "") {
                value.Application.StationId="station-unconfigured";
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop);
                timeout.CancelAfter(2000);
                try {value.Application.StationId=await RegistryApplicationConfigurationStore.ReadStationAsync(value.LocalDatabase.Build(),timeout.Token);}
                catch(Exception ex) when(!_stop.IsCancellationRequested&&ex is IOException or Microsoft.Data.SqlClient.SqlException or OperationCanceledException) {}
            }
            await Task.Run(()=>_registry.Save(value,_loaded.Revision),_stop);
            _loaded=value;_databaseChecks=null;_nextDatabaseCheck=0;
            _model=new(value){PrinterNames=_queues,TemplateNames=_templates};
            PopulateRows(preserveScroll:true);
            Notice("Сохранено.");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){return;}
        catch(Exception ex){Notice(ex.Message,true);return;}
        finally{_busy=false;UpdateEnabled();}
        if(_restarting){_restartAgain=true;return;}
        _restarting=true;
        try {
            do {
                _restartAgain=false;
                Notice("Сохранено. Ожидание перезапуска.");
                Notice(await StartOrRestartServiceAsync(afterSave:true));
            } while(_restartAgain&&!_stop.IsCancellationRequested);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception ex){Notice("Сохранено. "+ex.Message,true);}
        finally{_restarting=false;RefreshDatabaseStatus();}
    }
    private static IDisposable TakeEquipmentStop(int timeoutMs=0) {
        var mutex=new Mutex(false,@"Global\PackLabelling.Equipment");bool owned=false;
        try{try{owned=mutex.WaitOne(timeoutMs);}catch(AbandonedMutexException){owned=true;}if(!owned)throw new InvalidOperationException("Служба оборудования работает. Сначала остановите её или восстановите связь с интерфейсом.");return new MutexLease(mutex);}
        catch{mutex.Dispose();throw;}
    }
    private sealed class MutexLease(Mutex mutex):IDisposable{public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
    internal async Task RecoverLocalAccessAsync() {
        await ActivateAsync();
        if(_busy||_online||!Administrator||_model is null)return;if(_client.IsFormTest){Notice("Проверка формы: доступ к SQL не выполняется.");return;}_busy=true;UpdateEnabled();
        try {
            var value=_model.Build();await Task.Run(()=>{using var exclusive=TakeEquipmentStop();LocalConfigurationRecovery.RestoreAsync(value,_registry,_stop).GetAwaiter().GetResult();},_stop);
            _loaded=value;ClearFields();_model=new(value){PrinterNames=_queues,TemplateNames=_templates};PopulateSections();
            Notice("Подключение к существующей БД восстановлено. Проверьте остальные настройки и нажмите «Сохранить».");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
    }
    internal async Task<string> StartOrRestartServiceAsync(bool afterSave=false,bool startOnly=false) {
        if(!afterSave&&(_busy||_restarting))throw new InvalidOperationException("Настройки заняты.");
        if(!Administrator)throw new UnauthorizedAccessException("Требуются права администратора.");
        if(_client.IsFormTest)return "Проверка формы.";
        if(!afterSave){_busy=true;UpdateEnabled();}
        _pendingServiceConfirmation=null;
        try {
            if(_registry.Read() is null&&!File.Exists(Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json")))
                throw new InvalidDataException("Сначала сохраните подключение и настройки.");
            string exe=Path.Combine(_serviceDirectory,"PackLabelling.Service.exe");if(!File.Exists(exe))throw new FileNotFoundException("Не найден исполняемый файл службы.");
            bool connected=_online;
            if(!connected) {
                try {
                    using var probe=CancellationTokenSource.CreateLinkedTokenSource(_stop);probe.CancelAfter(1500);
                    connected=(await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),probe.Token)).Accepted;
                } catch(Exception ex) when(!_stop.IsCancellationRequested&&ex is (IOException or TimeoutException or OperationCanceledException)) {}
            }
            if(connected&&startOnly)return "Служба уже запущена.";
            if(connected) {
                while(true) {
                    var stopped=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.RestartEquipmentService,DeferRestart:afterSave),_stop);
                    if(stopped.Accepted)break;
                    if(!afterSave||stopped.Message.Length>0)throw new InvalidOperationException(stopped.Message);
                    await Task.Delay(250,_stop);
                }
                await Task.Run(()=>{using var exclusive=TakeEquipmentStop(15000);},_stop);
            } else if(afterSave) {
                await Task.Run(()=>{using var exclusive=TakeEquipmentStop();},_stop);
            }
            if(afterSave&&_registry.Read() is {} latest)
                await _client.ChangePipeAsync(latest.Application.PipeName,_stop);
            using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+ServiceName);
            if(key is not null)
                await Task.Run(()=>StartRegisteredService(connected,startOnly,_stop),_stop);
            else {
                using var exclusive=startOnly?TakeEquipmentStop():null;
                using var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=_serviceDirectory})
                    ??throw new IOException("Не удалось запустить службу.");
            }
            string completed=connected?"Служба перезапущена.":"Служба запущена.";
            if(await WaitForServiceAsync())return completed;
            _pendingServiceConfirmation=completed;
            throw new TimeoutException(NoServiceReply);
        }
        finally{if(!afterSave){_busy=false;UpdateEnabled();}}
    }
    private static void StartRegisteredService(bool requestedStop,bool startOnly,CancellationToken ct) {
        using var service=new ServiceController(ServiceName);
        if(requestedStop)service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
        else {
            if(service.Status==ServiceControllerStatus.Running&&!startOnly) {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
            } else if(service.Status==ServiceControllerStatus.StopPending)
                service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
        }
        ct.ThrowIfCancellationRequested();
        service.Refresh();
        if(service.Status==ServiceControllerStatus.Stopped)service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(25));
    }
    private async Task<bool> WaitForServiceAsync() {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            while(true) {
                try {
                    if((await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),timeout.Token)).Accepted)return true;
                } catch(Exception ex) when(!timeout.IsCancellationRequested&&ex is (IOException or OperationCanceledException or TimeoutException)) { }
                await Task.Delay(350,timeout.Token);
            }
        } catch(OperationCanceledException) when(!_stop.IsCancellationRequested) {return false;}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_responsiveLayout.IsReady) return;
        int w=Width,h=Height;
        _responsiveLayout.SetBounds(_title, 16,8,360,36);
        const int tabHeight=54;
        int tabsTop=h-2*tabHeight-8;
        _responsiveLayout.SetBounds(_settingsTabs, 16,tabsTop+tabHeight,Math.Max(1,w-32),tabHeight);
        _responsiveLayout.SetBounds(_sectionTabs, 16,tabsTop,Math.Max(1,w-32),tabHeight);
        int fieldsTop=56;
        if(_databaseStatus.Visible){_responsiveLayout.SetBounds(_databaseStatus,16,49,Math.Max(1,w-32),48);fieldsTop=103;}
        if(_blowHost?.Visible==true){_responsiveLayout.SetBounds(_blowHost, 16,50,Math.Max(1,w-32),33);fieldsTop=89;}
        int row=tabsTop-156;
        bool keyVisible=_key.Visible||_fixedKey.Visible;
        int fieldsBottom=keyVisible?row-8:tabsTop-106;
        _responsiveLayout.SetBounds(_fieldHost, 16,fieldsTop,Math.Max(1,w-32),Math.Max(1,fieldsBottom-fieldsTop));
        _responsiveLayout.SetBounds(_key, 16,row,Math.Max(160,(w-32)/2),40);
        _responsiveLayout.SetBounds(_fixedKey, _key.Left,_key.Top,_key.Width,_key.Height);
        _responsiveLayout.SetBounds(_message,16,tabsTop-104,Math.Max(1,w-32),38);
        const int gap=8,buttonHeight=56;
        int buttonWidth=Math.Clamp((w-32-4*gap)/5,1,228);
        int bottomRow=tabsTop-64;
        foreach(var button in new[]{_editSettings,_visual,_sqlEditor,_reconcileRolls})
            _responsiveLayout.SetBounds(button,16,bottomRow,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_add,16+buttonWidth+gap,bottomRow,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_remove,16+2*(buttonWidth+gap),bottomRow,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_reload,w-16-2*buttonWidth-gap,bottomRow,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_save,w-16-buttonWidth,bottomRow,buttonWidth,buttonHeight);
    }
    internal void CheckOfflineSettings() {
        if(!Administrator||_online||!_activated||_model is null)throw new InvalidOperationException("Offline administrator settings did not initialize independently of SQL and the equipment service.");
        if(_registry.Read() is not null||File.Exists(Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json")))throw new InvalidOperationException("The offline test requires an isolated package without live configuration.");
        string selected=_sectionTabs.SelectedTab?.Text??"Общие настройки";SelectSection("Локальная SQL-база");
        var definition=_model.Rows().Single(r=>r.Secret&&r.Group=="Локальная SQL-база");string original=_model.Value(definition),probe="fixture-only;quote'\" password";
        try {
            _model.Set(definition,probe);PopulateRows();
            var box=(TextBox)_inputs.Single(pair=>pair.Definition.Secret).Input;
            if(!box.UseSystemPasswordChar||box.Text!=probe)throw new InvalidOperationException("The masked password editor did not load the original value.");
            if(!CommitFields()||_model.Build().LocalDatabase.Password!=probe)throw new InvalidOperationException("Opening the password editor corrupted its value.");
        } finally {_model.Set(definition,original);ClearFields();SelectSection(selected);}
        CheckLayout();
    }
    internal async Task CheckDatabaseStatusAsync() {
        string selected=_sectionTabs.SelectedTab?.Text??"Общие настройки";
        try {
            SelectSection("Локальная SQL-база");
            await CheckDatabasesAsync(_loaded??throw new InvalidOperationException("Settings did not load."));
            if(!_databaseStatus.Text.StartsWith("Connected",StringComparison.Ordinal)||
                _databaseStatus.Bottom>_fieldHost.Top)
                throw new InvalidOperationException("The local database status is missing or overlaps the settings.");
            SelectSection("Удалённая SQL-база");
            if(!_databaseStatus.Text.StartsWith("Error — ",StringComparison.Ordinal)||
                _databaseStatus.Bottom>_fieldHost.Top)
                throw new InvalidOperationException("The remote database error is missing or overlaps the settings.");
        } finally {SelectSection(selected);}
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        LayoutAudit.Check(_fields);
        if(_fields.RowCount!=(_inputs.Count+1)/2)
            throw new InvalidOperationException("Settings must display two fields per row.");
        PerformLayout();foreach(var c in Controls.Cast<Control>().Where(c=>c.Visible))if(!ClientRectangle.Contains(c.Bounds))throw new InvalidOperationException("Administrator settings controls are clipped.");
        foreach(var button in Controls.OfType<RoundedButton>().Where(b=>b.Visible))
            if(button.Top!=_save.Top||button.Height!=_save.Height)
                throw new InvalidOperationException("Settings actions must share the same bottom row and height.");
        if(_settingsTabs.ItemSize.Height<40||_settingsTabs.Top<=_save.Bottom||_sectionTabs.Top<=_save.Bottom||_save.Height<56)
            throw new InvalidOperationException("Settings tabs must remain large and below the controls.");
    }
}
