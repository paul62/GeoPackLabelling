using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class AdministratorSettingsPanel:UserControl {
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly Func<UiSnapshot?> _snapshot;
    private readonly WindowsRegistrySettings _registry=new();
    private ApplicationSettingsEditor? _model;
    private RegisteredApplicationSettings? _loaded;
    private bool _busy,_populating,_online,_activated;
    private int _editingPasswordRow=-1;
    private string[] _queues=[];
    private readonly string _serviceDirectory=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service"));
    private readonly TabControl _settingsTabs=new(){Alignment=TabAlignment.Bottom,Font=Theme.ActionFont,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Fixed,ItemSize=new(216,44)};
    private readonly TabControl _sectionTabs=new(){Alignment=TabAlignment.Bottom,Font=Theme.ActionFont,DrawMode=TabDrawMode.OwnerDrawFixed,Padding=new(16,10),ShowToolTips=true,Visible=false};
    private readonly DataGridView _grid=new();
    private readonly Label _title=Theme.Label("Настройки администратора",22),_message=Theme.Label("",18),_queueStatus=Theme.Label("",16);
    private readonly Button _save=Theme.Button("Сохранить"),_reload=Theme.Button("Обновить"),_recover=Theme.Button("Восстановить доступ");
    private readonly Button _template=Theme.Button("Добавить макет"),_add=Theme.Button("Добавить привязку"),_remove=Theme.Button("Удалить привязку");
    private readonly Button _visual=Theme.Button("РЕДАКТОР MXL");
    private readonly TextBox _key=new(){Font=Theme.Font(19),PlaceholderText="Имя новой привязки"};
    private readonly ComboBox _fixedKey=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(19),Visible=false};
    private string[] _templates=[];
    private bool Administrator=>_client.IsFormTest||WindowsRegistrySettings.IsAdministrator;
    public AdministratorSettingsPanel(EquipmentClient client,CancellationToken stop,Func<UiSnapshot?> snapshot) {
        _client=client;_stop=stop;_snapshot=snapshot;Name="SettingsPage";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        _grid.AllowUserToAddRows=false;_grid.AllowUserToDeleteRows=false;_grid.AllowUserToResizeRows=false;_grid.RowHeadersVisible=false;
        _grid.BackgroundColor=Theme.Widget;_grid.Font=Theme.Font(19);_grid.RowTemplate.Height=42;_grid.ColumnHeadersHeight=44;
        _grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_grid.SelectionMode=DataGridViewSelectionMode.CellSelect;_grid.MultiSelect=false;
        _grid.ClipboardCopyMode=DataGridViewClipboardCopyMode.Disable;
        _grid.Columns.Add(new DataGridViewTextBoxColumn{Name="parameter",HeaderText="Параметр",ReadOnly=true,FillWeight=46,SortMode=DataGridViewColumnSortMode.NotSortable});
        _grid.Columns.Add(new DataGridViewTextBoxColumn{Name="value",HeaderText="Значение",FillWeight=54,SortMode=DataGridViewColumnSortMode.NotSortable});
        _grid.CellFormatting+=(_,e)=>{if(e.ColumnIndex==1&&e.RowIndex>=0&&e.RowIndex!=_editingPasswordRow&&_grid.Rows[e.RowIndex].Tag is ApplicationSettingRow {Secret:true}){e.Value=string.IsNullOrEmpty(Convert.ToString(e.Value))?"":"••••••••";e.FormattingApplied=true;}};
        _grid.CellBeginEdit+=(_,e)=>{_editingPasswordRow=_grid.Rows[e.RowIndex].Tag is ApplicationSettingRow {Secret:true}?e.RowIndex:-1;};
        _grid.CellEndEdit+=(_,e)=>{_editingPasswordRow=-1;_grid.InvalidateRow(e.RowIndex);RefreshDerivedQr();};
        _grid.EditingControlShowing+=(_,e)=> {
            var row=_grid.CurrentCell?.OwningRow.Tag as ApplicationSettingRow;
            if(e.Control is TextBox text)text.UseSystemPasswordChar=row?.Secret==true;
            if(e.Control is ComboBox combo){combo.DropDownStyle=row?.AllowCustom==true?ComboBoxStyle.DropDown:ComboBoxStyle.DropDownList;combo.MaxDropDownItems=8;combo.DropDownWidth=Math.Max(combo.Width,700);}
        };
        _grid.CellValidating+=(_,e)=> {
            if(e.ColumnIndex!=1||e.RowIndex<0||_populating)return;
            if(_grid.Rows[e.RowIndex].Tag is not ApplicationSettingRow row||row.ReadOnly||row.Map)return;
            string text=Convert.ToString(e.FormattedValue,CultureInfo.InvariantCulture)??"";
            try{_model?.Set(row,text);if(row.AllowCustom&&_grid.Rows[e.RowIndex].Cells[1] is DataGridViewComboBoxCell combo&&!combo.Items.Contains(text))combo.Items.Add(text);}
            catch(Exception ex){e.Cancel=true;Notice(ex.Message,true);}
        };
        _grid.DataError+=(_,e)=>{e.ThrowException=false;};
        _grid.SelectionChanged+=(_,_)=>UpdateBindingControls();
        _settingsTabs.Selecting+=(_,e)=>{if(!_populating&&!_grid.EndEdit())e.Cancel=true;};
        _sectionTabs.Selecting+=(_,e)=>{if(!_populating&&!_grid.EndEdit())e.Cancel=true;};
        _settingsTabs.DrawItem+=DrawNavigationTab;
        _sectionTabs.DrawItem+=DrawNavigationTab;
        _settingsTabs.SelectedIndexChanged+=(_,_)=>PopulateGroupChoices();
        _sectionTabs.SelectedIndexChanged+=(_,_)=>PopulateRows();
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        _recover.Click+=async(_,_)=>await RecoverAsync();
        _template.Click+=(_,_)=>ImportTemplate();
        _visual.Click+=(_,_)=>EditVisualBindings();
        _add.Click+=(_,_)=>{try{if(_model is not null&&Selected is {} row){_model.Add(row,_fixedKey.Visible?_fixedKey.Text:_key.Text);_key.Clear();PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        _remove.Click+=(_,_)=>{try{if(_model is not null&&Selected is {} row){_model.Delete(row);PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        _fixedKey.Items.AddRange(["Roll","Pallet"]);_fixedKey.SelectedIndex=0;
        Controls.AddRange([_title,_settingsTabs,_sectionTabs,_grid,_message,_queueStatus,_save,_reload,_recover,_template,_key,_fixedKey,_add,_remove,_visual]);UpdateEnabled();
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
    private void UpdateQrContext() {
        if(_model is null)return;var snapshot=_snapshot();
        var unit=snapshot?.Roll?.Product.Code==snapshot?.Product.Code?snapshot?.Roll:snapshot?.Pallet?.Product.Code==snapshot?.Product.Code?snapshot?.Pallet:null;
        _model.QrFields=unit?.LabelFields;
    }
    private void RefreshDerivedQr() {
        if(_model is null||_populating||_grid.IsCurrentCellInEditMode||IsDisposed)return;
        UpdateQrContext();
        foreach(DataGridViewRow row in _grid.Rows)if(row.Tag is ApplicationSettingRow definition&&definition.Path[^1]=="qrRandomLength")row.Cells[1].Value=_model.Value(definition);
    }
    private ApplicationSettingRow? Selected=>_grid.CurrentCell?.OwningRow.Tag as ApplicationSettingRow;
    public void Observe(UiSnapshot? snapshot,bool online){_online=online;UpdateEnabled();RefreshDerivedQr();}
    public Task ActivateAsync()=>_activated?Task.CompletedTask:LoadAsync();
    private async Task LoadAsync() {
        if(_busy||!Administrator)return;_busy=true;UpdateEnabled();
        try {
            RegisteredApplicationSettings? registered=_client.IsFormTest?null:_registry.Read();
            string path=Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json");if(!File.Exists(path))path=Path.Combine(_serviceDirectory,"appsettings.json");
            var fallback=_client.IsFormTest?FormSettings():File.Exists(path)?JsonSerializer.Deserialize<EquipmentOptions>(await File.ReadAllTextAsync(path,_stop),WireJson.Options):null;
            _loaded=registered??RegisteredApplicationSettings.From(fallback??new EquipmentOptions());
            if(_client.IsFormTest&&_loaded.Application.Plcs.Count==0)throw new InvalidDataException("Для проверки формы нужен полный комплект приложения.");
            if(!_client.IsFormTest&&registered is null&&_registry.Read(pending:true) is {} pending)_loaded=pending;
            if(registered is null&&_online) {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.GetEquipmentSettings),_stop);
                if(reply.Accepted&&reply.EquipmentSettings is {} saved)LocalConfigurationRecovery.ImportAddresses(_loaded.Application,saved.Values);
            }
            if(!_client.IsFormTest)TemplateStorage.PrepareShared(_loaded.Application,_serviceDirectory);
            foreach(var plc in _loaded.Application.Plcs)plc.PollMs=100;
            LoadProfiles(_loaded.Application);_model=new(_loaded){PrinterNames=_queues};DiscoverTemplates();_model.TemplateNames=_templates;
            PopulateSections();_activated=true;Notice(registered is null?"Настройки ещё не сохранены в реестре. Проверьте подключение к локальной базе.":"Настройки загружены из реестра. Изменения потребуют перезапуска службы.");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
        if(_online&&_model is not null&&!IsDisposed&&!_stop.IsCancellationRequested)await PrintersAsync();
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
        if(_model is null)return;if(_client.IsFormTest){_templates=["roll.mxl","pallet.mxl"];return;}string root=TemplateStorage.Resolve(_model.Build().Application,_serviceDirectory);
        _templates=Directory.Exists(root)?Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8}).Take(4000).Where(p=>Path.GetExtension(p).Equals(".mxl",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(p).Equals(".prn",StringComparison.OrdinalIgnoreCase)).Take(1000).Select(p=>Path.GetRelativePath(root,p)).ToArray():[];
    }
    private static string Category(string group) => group switch {
        "Локальная SQL-база" or "Удалённая SQL-база"=>"Базы данных",
        "ERP и привязки" or "Логистический код" or "Смена партии и смены"=>"1С",
        "Цикл аппликатора" or "Опрос устройств"=>"ПЛК",
        _ when group.StartsWith("ПЛК: ",StringComparison.Ordinal)=>"ПЛК",
        _ when group.StartsWith("Принтер: ",StringComparison.Ordinal)=>"Печать",
        _ when group.StartsWith("Профиль MXL: ",StringComparison.Ordinal)=>"Макеты",
        _=>"Общие"
    };
    private IEnumerable<ApplicationSettingRow> VisibleRows() => _model!.Rows().Where(row=>
        row.Path[0]!="profiles"&&
        !(row.Path.Length>2&&row.Path[1]=="markers"&&row.Path[^1] is ("templateFile" or "mxlProfileFile"))&&
        !(row.Path.Length>2&&row.Path[1]=="erpArticles"&&row.Path[2]=="templates"));
    private void PopulateSections(string? selected=null) {
        if(_model is null)return;
        selected??=_sectionTabs.SelectedTab?.Text;
        if(_settingsTabs.TabPages.Count==0)
            foreach(string name in new[]{"Общие","Базы данных","ПЛК","Печать","1С","Макеты"})_settingsTabs.TabPages.Add(name);
        SelectSection(string.IsNullOrEmpty(selected)?"Общие настройки":selected);
    }
    private void SelectSection(string group) {
        if(!_grid.EndEdit())return;
        _populating=true;
        try {_settingsTabs.SelectedTab=_settingsTabs.TabPages.Cast<TabPage>().Single(t=>t.Text==Category(group));}
        finally {_populating=false;}
        PopulateGroupChoices(group);
    }
    private void PopulateGroupChoices(string? selected=null) {
        if(_model is null||_settingsTabs.SelectedTab is not {} tab||_populating)return;
        if(!_grid.EndEdit())return;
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
    private void PopulateRows() {
        if(_model is null||_populating||IsDisposed||_stop.IsCancellationRequested)return;if(!_grid.EndEdit())return;_populating=true;
        try {
            _grid.Rows.Clear();foreach(var row in VisibleRows().Where(r=>r.Group==_sectionTabs.SelectedTab?.Text)) {
                UpdateQrContext();
                string value=_model.Value(row);int n=_grid.Rows.Add(row.Caption,value);var display=_grid.Rows[n];display.Tag=row;
                display.Cells[1].ReadOnly=row.ReadOnly||row.Map;
                display.Cells[0].ToolTipText=string.Join(" / ",row.Path);
                if(row.Choices is {Length:>0}) {
                    var cell=new DataGridViewComboBoxCell{DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton,FlatStyle=FlatStyle.Flat,MaxDropDownItems=8};
                    foreach(string item in new[]{value}.Concat(row.Choices).Distinct(StringComparer.Ordinal))cell.Items.Add(item);
                    cell.Value=value;display.Cells[1]=cell;display.Cells[1].ReadOnly=row.ReadOnly;
                }
            }
        } finally{_populating=false;UpdateBindingControls();}
    }
    private void UpdateBindingControls() {
        _visual.Enabled=Administrator&&!_busy&&_model is not null;
        var row=Selected;bool fixedKey=row?.Map==true&&row.Path[^1]=="unitBindings";
        bool add=row?.Map==true;
        bool profile=row?.Path[0]=="profiles"&&!row.Path.Skip(2).Any(p=>p is "jobBindings" or "barcodes" or "namedTextFields" or "computedFields");
        bool remove=profile||row is {ReadOnly:false}&&row.Path.Any(p=>p is "templates" or "unitBindings" or "jobBindings" or "barcodes" or "namedTextFields" or "computedFields");
        _fixedKey.Visible=fixedKey;_key.Visible=add&&!fixedKey;
        _remove.Text=profile?"Удалить профиль":"Удалить привязку";
        _add.Visible=add;_remove.Visible=remove;
        _add.Enabled=_remove.Enabled=!_busy&&Administrator;
        bool layouts=_settingsTabs.SelectedTab?.Text=="Макеты";
        _template.Visible=_visual.Visible=layouts;
    }
    private void EditVisualBindings() {
        if(!Administrator||_busy||_model is null||!_grid.EndEdit())return;
        try {
            var options=_model.Build().Application;
            string root=TemplateStorage.Resolve(options,_serviceDirectory);
            string file=_templates.FirstOrDefault(t=>Path.GetExtension(t).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidDataException("Добавьте макет MXL.");
            var info=new FileInfo(Path.Combine(root,file));
            if(info.Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
            using var editor=new MxlBindingsForm(File.ReadAllBytes(info.FullName),null,_client,MarkerId.Roll,file,
                shared:true,preview:true,templateFile:file,options:options,templateRoot:root,saveBlowDurations:_model.ImportBlowDurations);
            editor.ShowDialog(this);
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    private void UpdateEnabled() {
        if(IsDisposed||_stop.IsCancellationRequested)return;
        bool enabled=Administrator&&!_busy;_save.Enabled=enabled&&_model is not null;_reload.Enabled=enabled;_grid.ReadOnly=!enabled;_settingsTabs.Enabled=_sectionTabs.Enabled=enabled;
        _recover.Enabled=enabled&&!_online&&_model is not null;
        _template.Enabled=enabled&&_model is not null;UpdateBindingControls();
    }
    private void Notice(string text,bool error=false){if(IsDisposed||_stop.IsCancellationRequested)return;_message.Text=text;_message.ForeColor=error?Theme.Red:Theme.Ink;}
    private async Task PrintersAsync() {
        if(_busy||!_online||!Administrator)return;_busy=true;UpdateEnabled();_queueStatus.Text="Чтение очередей службы…";
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),_stop);
            if(!reply.Accepted||reply.WindowsPrinters is null)throw new InvalidDataException(reply.Message);
            _queues=reply.WindowsPrinters.Names;if(_model is not null)_model.PrinterNames=_queues;
            _queueStatus.Text=$"Очередей: {_queues.Length} · {reply.WindowsPrinters.Account}";PopulateRows();
            var unavailable=_model?.Build().Application.Markers.Where(m=>m.Transport=="WindowsDriver"&&!_queues.Contains(m.WindowsPrinterName,StringComparer.OrdinalIgnoreCase)).Select(m=>m.WindowsPrinterName).ToArray();
            if(unavailable?.Length>0)Notice("Сохранённые очереди недоступны: "+string.Join(", ",unavailable));
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){_queueStatus.Text=ex.Message;Notice("Не удалось получить очереди именно из процесса службы.",true);}
        finally{_busy=false;UpdateEnabled();}
    }
    private async Task SaveAsync() {
        if(_busy||!Administrator||_model is null||_loaded is null)return;
        try {
            if(!_grid.EndEdit())return;_busy=true;UpdateEnabled();var value=_model.Build();value.Application.Simulation=false;
            if(_client.IsFormTest){_loaded=value;Notice("Проверка формы: настройки сохранены только в памяти.");return;}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop);timeout.CancelAfter(15000);
            string station=await RegistryApplicationConfigurationStore.ReadStationAsync(value.LocalDatabase.Build(),timeout.Token);
            if(value.Application.StationId is "station-unconfigured" or "REPLACE_WITH_UNIQUE_PC_ID" or "")value.Application.StationId=station;
            if(value.Application.StationId!=station)throw new InvalidDataException("StationId не совпадает с выбранной локальной базой.");
            value.Validate();value.UseSavedDeviceAddresses=false;
            bool stopping=_online;
            if(stopping) {
                if(_snapshot()?.ApplicationSettingsVersion!=WireJson.ApplicationSettingsVersion)throw new InvalidOperationException("Работает служба другой версии. Остановите её и запустите службу из нового комплекта.");
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.StopForSettings),timeout.Token);
                if(!reply.Accepted)throw new InvalidDataException(reply.Message);
            }
            await Task.Run(()=> {
                using var exclusive=TakeEquipmentStop(stopping?15000:0);
                new RegistryApplicationConfigurationStore(_registry).SaveAsync(JsonSerializer.Serialize(value,WireJson.Options),_loaded.Revision,timeout.Token).GetAwaiter().GetResult();
            },timeout.Token);
            _loaded=_registry.Read()??throw new IOException("Сохранение не подтверждено.");_model=new(_loaded){PrinterNames=_queues,TemplateNames=_templates};PopulateSections();
            Notice("Сохранено. Запустите службу двойным щелчком по её значку.");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        catch(OperationCanceledException){Notice("Ожидание завершено. Проверьте сохранённые настройки перед повтором.",true);}
        finally{_busy=false;UpdateEnabled();}
    }
    private static IDisposable TakeEquipmentStop(int timeoutMs=0) {
        var mutex=new Mutex(false,@"Global\PackLabelling.Equipment");bool owned=false;
        try{try{owned=mutex.WaitOne(timeoutMs);}catch(AbandonedMutexException){owned=true;}if(!owned)throw new InvalidOperationException("Служба оборудования работает. Сначала остановите её или восстановите связь с интерфейсом.");return new MutexLease(mutex);}
        catch{mutex.Dispose();throw;}
    }
    private sealed class MutexLease(Mutex mutex):IDisposable{public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
    private async Task RecoverAsync() {
        if(_busy||_online||!Administrator||_model is null)return;if(_client.IsFormTest){Notice("Проверка формы: доступ к SQL не выполняется.");return;}_busy=true;UpdateEnabled();
        try {
            var value=_model.Build();await Task.Run(()=>{using var exclusive=TakeEquipmentStop();LocalConfigurationRecovery.RestoreAsync(value,_registry,_stop).GetAwaiter().GetResult();},_stop);
            _loaded=value;_model=new(value){PrinterNames=_queues,TemplateNames=_templates};PopulateSections();
            Notice("Подключение к существующей БД восстановлено. Проверьте остальные настройки и нажмите «Сохранить».");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
    }
    internal async Task<string> StartOrRestartServiceAsync() {
        if(_busy)throw new InvalidOperationException("Настройки заняты.");
        if(!Administrator)throw new UnauthorizedAccessException("Требуются права администратора.");
        if(_client.IsFormTest)return "Проверка формы.";
        _busy=true;UpdateEnabled();
        try {
            if(_registry.Read() is null)throw new InvalidDataException("Сначала сохраните подключение и настройки в реестре.");
            string exe=Path.Combine(_serviceDirectory,"PackLabelling.Service.exe");if(!File.Exists(exe))throw new FileNotFoundException("Не найден исполняемый файл службы.");
            bool connected=_online;
            if(!connected) {
                try {
                    using var probe=CancellationTokenSource.CreateLinkedTokenSource(_stop);probe.CancelAfter(1500);
                    connected=(await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),probe.Token)).Accepted;
                } catch(Exception ex) when(!_stop.IsCancellationRequested&&ex is (IOException or TimeoutException or OperationCanceledException)) {}
            }
            if(connected) {
                var stopped=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.RestartEquipmentService),_stop);
                if(!stopped.Accepted)throw new InvalidOperationException(stopped.Message);
                await Task.Run(()=>{using var exclusive=TakeEquipmentStop(15000);},_stop);
            }
            using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PackLabelling.Equipment");
            if(key is not null) {
                var start=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
                start.ArgumentList.Add("-NoProfile");start.ArgumentList.Add("-Command");
                start.ArgumentList.Add(connected
                    ?"$ErrorActionPreference='Stop'; $service=Get-Service 'PackLabelling.Equipment'; $service.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(15)); Start-Service $service"
                    :"$ErrorActionPreference='Stop'; $service=Get-Service 'PackLabelling.Equipment'; if ($service.Status -eq 'Running') { Restart-Service $service } else { Start-Service $service }");
                using var process=Process.Start(start)??throw new IOException("Не удалось запустить службу.");await process.WaitForExitAsync(_stop);if(process.ExitCode!=0)throw new IOException("Windows не запустила службу. Проверьте её регистрацию и учётную запись.");
            } else {
                using var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=_serviceDirectory})
                    ??throw new IOException("Не удалось запустить службу.");
            }
            return connected?"Служба перезапускается.":"Служба запускается.";
        }
        finally{_busy=false;UpdateEnabled();}
    }
    private void ImportTemplate() {
        if(_model is null||!Administrator)return;if(_client.IsFormTest){Notice("Проверка формы: файлы не копируются.");return;}
        using var dialog=new OpenFileDialog{Filter="Макеты (*.mxl;*.prn)|*.mxl;*.prn",CheckFileExists=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try {
            if(new FileInfo(dialog.FileName).Length>20*1024*1024)throw new InvalidDataException("Макет превышает 20 МБ.");
            string root=TemplateStorage.Resolve(_model.Build().Application,_serviceDirectory);string folder=Path.Combine(root,"Imported");Directory.CreateDirectory(folder);
            string name=Path.GetFileNameWithoutExtension(dialog.FileName)+"-"+Guid.NewGuid().ToString("N")[..8]+Path.GetExtension(dialog.FileName);File.Copy(dialog.FileName,Path.Combine(folder,name),false);
            DiscoverTemplates();_model.TemplateNames=_templates;PopulateRows();Notice("Макет добавлен. Назначьте его артикулу.");
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;
        int w=Width,h=Height;
        _title.SetBounds(16,8,360,36);
        _visual.SetBounds(w-280,8,264,40);
        const int tabHeight=54;
        int tabsTop=h-2*tabHeight-8;
        _settingsTabs.SetBounds(16,tabsTop+tabHeight,Math.Max(1,w-32),tabHeight);
        _sectionTabs.SetBounds(16,tabsTop,Math.Max(1,w-32),tabHeight);
        int row=tabsTop-196;
        _grid.SetBounds(18,56,Math.Max(1,w-36),Math.Max(80,row-64));
        _key.SetBounds(16,row,Math.Max(160,w-760),40);_fixedKey.SetBounds(_key.Left,_key.Top,_key.Width,_key.Height);
        int actionX=w-716;foreach(var button in new[]{_add,_remove}){button.SetBounds(actionX,row,228,44);actionX+=236;}
        _message.SetBounds(16,tabsTop-144,Math.Max(1,w-32),44);_queueStatus.SetBounds(16,tabsTop-100,Math.Max(1,w-32),28);
        int width=Math.Max(1,(w-16*2-3*8)/4),x=16;
        foreach(var button in new[]{_template,_recover,_reload,_save}){button.SetBounds(x,tabsTop-64,width,56);x+=width+8;}
    }
    internal void CheckOfflineSettings() {
        if(!Administrator||_online||!_activated||_model is null||!_recover.Enabled)throw new InvalidOperationException("Offline administrator settings did not initialize independently of SQL and the equipment service.");
        if(_registry.Read() is not null||File.Exists(Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json")))throw new InvalidOperationException("The offline test requires an isolated package without live configuration.");
        string selected=_sectionTabs.SelectedTab?.Text??"Общие настройки";SelectSection("Локальная SQL-база");
        var definition=_model.Rows().Single(r=>r.Secret&&r.Group=="Локальная SQL-база");string original=_model.Value(definition),probe="fixture-only;quote'\" password";
        try {
            _model.Set(definition,probe);PopulateRows();
            var row=_grid.Rows.Cast<DataGridViewRow>().Single(r=>r.Tag is ApplicationSettingRow x&&x.Secret);
            _grid.CurrentCell=row.Cells[1];if(!_grid.BeginEdit(true)||_grid.EditingControl is not TextBox box||!box.UseSystemPasswordChar||box.Text!=probe)throw new InvalidOperationException("The masked password editor did not load the original value.");
            if(!_grid.EndEdit()||_model.Build().LocalDatabase.Password!=probe)throw new InvalidOperationException("Opening the password editor corrupted its value.");
        } finally {_model.Set(definition,original);SelectSection(selected);}
        CheckLayout();
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        PerformLayout();foreach(var c in Controls.Cast<Control>().Where(c=>c.Visible))if(!ClientRectangle.Contains(c.Bounds))throw new InvalidOperationException("Administrator settings controls are clipped.");
        if(_settingsTabs.ItemSize.Height<40||_settingsTabs.Top<=_save.Bottom||_sectionTabs.Top<=_save.Bottom||_save.Height<56)
            throw new InvalidOperationException("Settings tabs must remain large and below the controls.");
        foreach(DataGridViewRow display in _grid.Rows)if(display.Tag is ApplicationSettingRow {Choices.Length:>0}&&display.Cells[1] is not DataGridViewComboBoxCell)throw new InvalidOperationException("A predefined setting is not a dropdown.");
    }
}
