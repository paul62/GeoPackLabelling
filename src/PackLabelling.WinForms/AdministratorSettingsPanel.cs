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
    private readonly ComboBox _section=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(22)};
    private readonly DataGridView _grid=new();
    private readonly Label _title=Theme.Label("Настройки администратора",22),_message=Theme.Label("",18),_queueStatus=Theme.Label("",16);
    private readonly Button _save=Theme.Button("Сохранить"),_reload=Theme.Button("Обновить"),_printers=Theme.Button("Принтеры"),_recover=Theme.Button("Восстановить доступ"),_start=Theme.Button("Запустить службу");
    private readonly Button _profile=Theme.Button("Добавить профиль"),_template=Theme.Button("Добавить макет"),_add=Theme.Button("Добавить привязку"),_remove=Theme.Button("Удалить привязку");
    private readonly Button _visual=Theme.Button("ПРИВЯЗКИ НА МАКЕТЕ");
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
        _section.SelectedIndexChanged+=(_,_)=>PopulateRows();
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        _printers.Click+=async(_,_)=>await PrintersAsync();_recover.Click+=async(_,_)=>await RecoverAsync();_start.Click+=async(_,_)=>await StartServiceAsync();
        _profile.Click+=(_,_)=>ImportProfile();_template.Click+=(_,_)=>ImportTemplate();
        _visual.Click+=(_,_)=>EditVisualBindings();
        _add.Click+=(_,_)=>{try{if(_model is not null&&Selected is {} row){_model.Add(row,_fixedKey.Visible?_fixedKey.Text:_key.Text);_key.Clear();PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        _remove.Click+=(_,_)=>{try{if(_model is not null&&Selected is {} row){_model.Delete(row);PopulateRows();}}catch(Exception ex){Notice(ex.Message,true);}};
        _fixedKey.Items.AddRange(["Roll","Pallet"]);_fixedKey.SelectedIndex=0;
        Controls.AddRange([_title,_section,_grid,_message,_queueStatus,_save,_reload,_printers,_recover,_start,_profile,_template,_key,_fixedKey,_add,_remove,_visual]);UpdateEnabled();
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
            LoadProfiles(_loaded.Application);_model=new(_loaded){PrinterNames=_queues};DiscoverTemplates();_model.TemplateNames=_templates;
            PopulateSections();_activated=true;Notice(registered is null?"Настройки ещё не сохранены в реестре. Проверьте подключение к локальной базе.":"Настройки загружены из реестра. Изменения потребуют перезапуска службы.");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
        if(_online&&_model is not null&&!IsDisposed&&!_stop.IsCancellationRequested)await PrintersAsync();
    }
    private void LoadProfiles(EquipmentOptions options) {
        var paths=options.Markers.Select(m=>m.MxlProfileFile).Concat(options.ErpArticles.Templates.Values.SelectMany(t=>new[]{t.RollProfile,t.PalletProfile})).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct();
        string root=Path.GetFullPath(Path.Combine(_serviceDirectory,options.TemplatesDirectory))+Path.DirectorySeparatorChar;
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
        if(_model is null)return;if(_client.IsFormTest){_templates=["roll.mxl","pallet.mxl"];return;}string root=Path.GetFullPath(Path.Combine(_serviceDirectory,_model.Build().Application.TemplatesDirectory));
        _templates=Directory.Exists(root)?Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8}).Take(4000).Where(p=>Path.GetExtension(p).Equals(".mxl",StringComparison.OrdinalIgnoreCase)||Path.GetExtension(p).Equals(".prn",StringComparison.OrdinalIgnoreCase)).Take(1000).Select(p=>Path.GetRelativePath(root,p)).ToArray():[];
    }
    private void PopulateSections(string? selected=null) {
        if(_model is null)return;selected??=_section.Text;_section.Items.Clear();_section.Items.AddRange(_model.Rows().Select(r=>r.Group).Distinct().Cast<object>().ToArray());
        int index=_section.Items.IndexOf(selected??"");_section.SelectedIndex=index>=0?index:_section.Items.Count>0?0:-1;PopulateRows();
    }
    private void PopulateRows() {
        if(_model is null||_populating||IsDisposed||_stop.IsCancellationRequested)return;if(!_grid.EndEdit())return;_populating=true;
        try {
            _grid.Rows.Clear();foreach(var row in _model.Rows().Where(r=>r.Group==_section.Text)) {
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
        _visual.Enabled=Administrator&&!_busy&&Selected?.Path[0]=="profiles";
        var row=Selected;bool fixedKey=row?.Map==true&&row.Path[^1]=="unitBindings";
        _fixedKey.Visible=fixedKey;_key.Visible=!fixedKey;
        _remove.Text=row?.Path[0]=="profiles"&&!row.Path.Skip(2).Any(p=>p is "jobBindings" or "barcodes" or "namedTextFields")?"Удалить профиль":"Удалить привязку";
        _add.Enabled=!_busy&&Administrator&&row?.Map==true;_remove.Enabled=!_busy&&Administrator&&row is not null&&!row.ReadOnly;
    }
    private void EditVisualBindings() {
        if(!Administrator||_busy||_model is null||!_grid.EndEdit()||Selected is not {} row||row.Path[0]!="profiles")return;
        try {
            string profileName=row.Path[1];var options=_model.Build().Application;
            var candidates=options.Markers.Where(m=>m.MxlProfileFile==profileName).Select(m=>m.TemplateFile)
                .Concat(options.ErpArticles.Templates.Values.SelectMany(t=>new[]{(t.RollProfile,t.RollMxl),(t.PalletProfile,t.PalletMxl)})
                    .Where(t=>t.Item1==profileName).Select(t=>t.Item2))
                .Where(t=>Path.GetExtension(t).Equals(".mxl",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(candidates.Length==0)throw new InvalidOperationException("Сначала назначьте этот профиль и макет MXL принтеру или привязке ERP.");
            string root=Path.GetFullPath(Path.Combine(_serviceDirectory,options.TemplatesDirectory))+Path.DirectorySeparatorChar;
            string Inside(string file) {
                string path=Path.GetFullPath(Path.Combine(root,file));
                if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Макет выходит за папку Templates.");
                return path;
            }
            string path=Inside(candidates[0]);
            if(candidates.Length>1) {
                using var picker=new OpenFileDialog{Title="Выберите один из MXL, использующих профиль "+profileName,Filter="Макет 1С (*.mxl)|*.mxl",InitialDirectory=root,FileName=path,CheckFileExists=true,RestoreDirectory=true};
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                path=Path.GetFullPath(picker.FileName);
                if(!candidates.Any(c=>string.Equals(Inside(c),path,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Выберите макет, которому назначен профиль "+profileName+".");
            }
            if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("MXL должен иметь размер до 5 МБ.");
            var marker=options.Markers.FirstOrDefault(m=>m.MxlProfileFile==profileName&&string.Equals(Inside(m.TemplateFile),path,StringComparison.OrdinalIgnoreCase))?.Id
                ??(options.ErpArticles.Templates.Values.Any(t=>t.PalletProfile==profileName&&string.Equals(Inside(t.PalletMxl),path,StringComparison.OrdinalIgnoreCase))?MarkerId.PalletSide1:MarkerId.Roll);
            byte[] source=File.ReadAllBytes(path);
            using var editor=new MxlBindingsForm(source,options.MxlProfiles[profileName],_client,marker,Path.GetFileName(path));
            if(editor.ShowDialog(this)!=DialogResult.OK)return;
            if(new FileInfo(path).Length>5*1024*1024||LabelIdentity.Hash(File.ReadAllBytes(path))!=LabelIdentity.Hash(source))
                throw new InvalidOperationException("MXL изменён после открытия редактора. Откройте его повторно и проверьте привязки.");
            var edited=JsonSerializer.Deserialize<LabelProfile>(editor.ProfileJson,WireJson.Options)!;
            foreach(string candidate in candidates) {
                string shared=Inside(candidate);
                if(new FileInfo(shared).Length>5*1024*1024)throw new InvalidDataException("MXL должен иметь размер до 5 МБ: "+candidate);
                try{edited.ValidateNames(MxlDocument.Load(File.ReadAllBytes(shared)));}
                catch(InvalidDataException ex){throw new InvalidDataException("Общий профиль несовместим с макетом "+candidate+": "+ex.Message,ex);}
            }
            _model.ImportProfile(profileName,editor.ProfileJson);PopulateSections("Профиль MXL: "+profileName);
            Notice("Привязки изменены в профиле. Нажмите «Сохранить» и перезапустите службу. Исходный MXL не изменён.");
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    private void UpdateEnabled() {
        if(IsDisposed||_stop.IsCancellationRequested)return;
        bool enabled=Administrator&&!_busy;_save.Enabled=enabled&&_model is not null;_reload.Enabled=enabled;_grid.ReadOnly=!enabled;_section.Enabled=enabled;
        _printers.Enabled=enabled&&_online&&_model is not null;_recover.Enabled=enabled&&!_online&&_model is not null;_start.Enabled=enabled;
        _profile.Enabled=_template.Enabled=enabled&&_model is not null;UpdateBindingControls();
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
                if(_snapshot()?.ApplicationSettingsVersion!=1)throw new InvalidOperationException("Работает служба старой версии. Остановите её и запустите службу из нового комплекта.");
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.StopForSettings),timeout.Token);
                if(!reply.Accepted)throw new InvalidDataException(reply.Message);
            }
            await Task.Run(()=> {
                using var exclusive=TakeEquipmentStop(stopping?15000:0);
                new RegistryApplicationConfigurationStore(_registry).SaveAsync(JsonSerializer.Serialize(value,WireJson.Options),_loaded.Revision,timeout.Token).GetAwaiter().GetResult();
            },timeout.Token);
            _loaded=_registry.Read()??throw new IOException("Сохранение не подтверждено.");_model=new(_loaded){PrinterNames=_queues,TemplateNames=_templates};PopulateSections();
            Notice("Сохранено в реестре. Нажмите «Запустить службу»; после изменения канала связи перезапустите и интерфейс.");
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
    private async Task StartServiceAsync() {
        if(_busy||!Administrator)return;if(_client.IsFormTest){Notice("Проверка формы: служба не запускается.");return;}_busy=true;UpdateEnabled();
        try {
            if(_registry.Read() is null)throw new InvalidDataException("Сначала сохраните подключение и настройки в реестре.");
            if(_online)throw new InvalidOperationException("Служба уже работает. Для применения сохранённых настроек остановите её штатным способом и запустите снова.");
            string exe=Path.Combine(_serviceDirectory,"PackLabelling.Service.exe");if(!File.Exists(exe))throw new FileNotFoundException("Не найден исполняемый файл службы.");
            using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PackLabelling.Equipment");
            if(key is not null) {
                var start=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("-NoProfile");start.ArgumentList.Add("-Command");start.ArgumentList.Add("$ErrorActionPreference='Stop'; Start-Service -Name 'PackLabelling.Equipment'");
                using var process=Process.Start(start)??throw new IOException("Не удалось запустить службу.");await process.WaitForExitAsync(_stop);if(process.ExitCode!=0)throw new IOException("Windows не запустила службу. Проверьте её регистрацию и учётную запись.");
            } else Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=_serviceDirectory});
            Notice("Служба запускается. Дождитесь соединения; после запуска проверьте маркировку.");
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is not OperationCanceledException){Notice(ex.Message,true);}
        finally{_busy=false;UpdateEnabled();}
    }
    private void ImportProfile() {
        if(_model is null||!Administrator)return;
        using var dialog=new OpenFileDialog{Filter="Профиль MXL (*.json)|*.json",CheckFileExists=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{if(new FileInfo(dialog.FileName).Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");string name=Path.GetFileName(dialog.FileName);_model.ImportProfile(name,File.ReadAllText(dialog.FileName));PopulateSections("Профиль MXL: "+name);Notice("Профиль добавлен в настройки. Исходный файл не изменён.");}catch(Exception ex){Notice(ex.Message,true);}
    }
    private void ImportTemplate() {
        if(_model is null||!Administrator)return;if(_client.IsFormTest){Notice("Проверка формы: файлы не копируются.");return;}
        using var dialog=new OpenFileDialog{Filter="Макеты (*.mxl;*.prn)|*.mxl;*.prn",CheckFileExists=true};if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try {
            if(new FileInfo(dialog.FileName).Length>20*1024*1024)throw new InvalidDataException("Макет превышает 20 МБ.");
            string root=Path.GetFullPath(Path.Combine(_serviceDirectory,_model.Build().Application.TemplatesDirectory));string folder=Path.Combine(root,"Imported");Directory.CreateDirectory(folder);
            string name=Path.GetFileNameWithoutExtension(dialog.FileName)+"-"+Guid.NewGuid().ToString("N")[..8]+Path.GetExtension(dialog.FileName);File.Copy(dialog.FileName,Path.Combine(folder,name),false);
            DiscoverTemplates();_model.TemplateNames=_templates;PopulateRows();Notice("Макет добавлен: "+Path.Combine("Imported",name)+". Выберите его в строке принтера.");
        } catch(Exception ex){Notice(ex.Message,true);}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;
        int w=Width,h=Height;_title.SetBounds(16,8,360,36);_section.SetBounds(390,8,Math.Max(1,w-686),40);
        _visual.Font=Theme.Font(17);_visual.SetBounds(w-280,8,264,40);
        _grid.SetBounds(16,56,Math.Max(1,w-32),Math.Max(80,h-260));
        int row=h-196;_key.SetBounds(16,row,Math.Max(160,w-760),40);_fixedKey.SetBounds(_key.Left,_key.Top,_key.Width,_key.Height);
        int actionX=w-716;foreach(var button in new[]{_add,_remove,_profile}){button.Font=Theme.Font(18);button.SetBounds(actionX,row,228,44);actionX+=236;}
        _message.SetBounds(16,h-144,Math.Max(1,w-32),44);_queueStatus.SetBounds(16,h-100,Math.Max(1,w-32),28);
        int width=Math.Max(1,(w-16*2-5*8)/6),x=16;
        foreach(var button in new[]{_template,_recover,_start,_printers,_reload,_save}){button.Font=Theme.Font(18);button.SetBounds(x,h-64,width,56);x+=width+8;}
    }
    internal void CheckOfflineSettings() {
        if(!Administrator||_online||!_activated||_model is null||_printers.Enabled||!_recover.Enabled)throw new InvalidOperationException("Offline administrator settings did not initialize independently of SQL and the equipment service.");
        if(_registry.Read() is not null||File.Exists(Path.Combine(_serviceDirectory,"LocalConfig","appsettings.Local.json")))throw new InvalidOperationException("The offline test requires an isolated package without live configuration.");
        string selected=_section.Text;_section.SelectedItem="Локальная SQL-база";PopulateRows();
        var definition=_model.Rows().Single(r=>r.Secret&&r.Group=="Локальная SQL-база");string original=_model.Value(definition),probe="fixture-only;quote'\" password";
        try {
            _model.Set(definition,probe);PopulateRows();
            var row=_grid.Rows.Cast<DataGridViewRow>().Single(r=>r.Tag is ApplicationSettingRow x&&x.Secret);
            _grid.CurrentCell=row.Cells[1];if(!_grid.BeginEdit(true)||_grid.EditingControl is not TextBox box||!box.UseSystemPasswordChar||box.Text!=probe)throw new InvalidOperationException("The masked password editor did not load the original value.");
            if(!_grid.EndEdit()||_model.Build().LocalDatabase.Password!=probe)throw new InvalidOperationException("Opening the password editor corrupted its value.");
        } finally {_model.Set(definition,original);_section.SelectedItem=selected;PopulateRows();}
        CheckLayout();
    }
    internal void CheckLayout() {
        LayoutAudit.Check(this);
        PerformLayout();foreach(var c in Controls.Cast<Control>().Where(c=>c.Visible))if(!ClientRectangle.Contains(c.Bounds))throw new InvalidOperationException("Administrator settings controls are clipped.");
        if(_section.DropDownStyle!=ComboBoxStyle.DropDownList||_save.Height<56)throw new InvalidOperationException("Settings presets or touch controls changed.");
        foreach(DataGridViewRow display in _grid.Rows)if(display.Tag is ApplicationSettingRow {Choices.Length:>0}&&display.Cells[1] is not DataGridViewComboBoxCell)throw new InvalidOperationException("A predefined setting is not a dropdown.");
    }
}
