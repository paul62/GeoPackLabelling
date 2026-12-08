using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed partial class MxlBindingsForm {
    private sealed record TemplateChoice(string Name,string? Path){public override string ToString()=>Name;}
    private sealed record ProfileChoice(string? Name){public override string ToString()=>Name??"Без профиля";}
    private MxlDataProfileCatalog? _catalog;
    private string _templateRoot="";
    private readonly Dictionary<string,string> _changedProfiles=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> _savedProfiles=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> _savedLoose=new(StringComparer.OrdinalIgnoreCase);
    private int _templateVersion;
    private bool _templateLoading;
    private Dictionary<string,int> _savedBlowDurations=new(StringComparer.OrdinalIgnoreCase);
    private bool _blowDurationsChanged;
    private string? _templateFile,_profileName;
    private readonly Dictionary<string,(byte[] Bytes,string Profile)> _loose=new(StringComparer.OrdinalIgnoreCase);
    private bool _articlesLoaded;
    private int _articleLoads;
    private readonly SemaphoreSlim _articleGate=new(1,1);
    private readonly Dictionary<MarkerId,MxlProfileFiles.BindingSet> _commonDrafts=[];
    private string _commonName="";
    private string _commonBaseline="";
    private bool _saveCommon;
    private bool _hasCommon;
    private MarkerId CommonKind=>_editorMarker==MarkerId.Roll?MarkerId.Roll:MarkerId.PalletSide1;
    private string DefaultCommonName=>CommonKind==MarkerId.Roll?"Рулон":"Поддон";
    private MxlDataProfile CurrentBindings=>MxlDataProfile.Read(ProfileJson);
    private void InitializeCatalog(EquipmentOptions? options,string? root) {
        if(options is null&&!_client.IsFormTest)try{options=new WindowsRegistrySettings().Read()?.Application;}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Security.Cryptography.CryptographicException or JsonException){_status.Text=ex.Message;}
        _catalog=new(options??new());_templateRoot=Path.GetFullPath(root??(options is null?TemplateStorage.SharedDirectory:TemplateStorage.Resolve(options,Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service")))));
        foreach(string name in MxlProfileFiles.Names(options??new(),_templateRoot))
            _catalog.Save(name,MxlProfileFiles.Read(options??new(),_templateRoot,name));
        foreach(string name in _catalog.Names)_savedProfiles[name]=_catalog.Read(name);
        if(options is not null)_savedBlowDurations=new(options.MxlTemplateBlowAfterSensorMs,StringComparer.OrdinalIgnoreCase);
        _savedLoose[_templateFile??"Макет"]=ProfileJson;
        _loose[_templateFile??"Макет"]=(_bytes.ToArray(),ProfileJson);
        _refreshing=true;try {
            _templates.Items.Add(new TemplateChoice(_templateFile??"Макет",null));
            if(Directory.Exists(_templateRoot))foreach(string path in Directory.EnumerateFiles(_templateRoot,"*.mxl",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8}).Order(StringComparer.OrdinalIgnoreCase)) {
                string name=Path.GetRelativePath(_templateRoot,path).Replace('\\','/');
                if(!string.Equals(name,_templateFile?.Replace('\\','/'),StringComparison.OrdinalIgnoreCase)&&
                    (!_commonMode||ArticleTemplateCatalog.IsFor(name,MarkerId.Roll)||ArticleTemplateCatalog.IsFor(name,MarkerId.PalletSide1)))
                    _templates.Items.Add(new TemplateChoice(name,path));
            }
            _templates.SelectedIndex=0;
            string? assigned=_data?.ProfileName??(_templateFile is null?null:_catalog.Assigned(_templateFile));
            LoadModel(assigned is not null&&_catalog.Names.Contains(assigned,StringComparer.OrdinalIgnoreCase)?assigned:null);
        }finally{_refreshing=false;}
    }
    private void PopulateProfiles() {
        if(_commonMode) {
            bool updating=_refreshing;_refreshing=true;
            try {
                _profiles.Items.Clear();
                _profiles.Items.Add(new ProfileChoice(_commonName));
                if(!_hasCommon&&_canEditBindings)
                    _profiles.Items.AddRange(_catalog!.Names.Where(name=>name!=_commonName).Select(name=>new ProfileChoice(name)).Cast<object>().ToArray());
                _profiles.SelectedIndex=0;
                _profiles.Enabled=_profiles.Items.Count>1;
                _deleteProfile.Enabled=_hasCommon&&MxlProfileFiles.ReadForKind(_templateRoot,CommonKind)?.Data is not null;
                if(_templateFile is not null)_blowDuration.Value=_catalog!.BlowAfterSensorMs(_templateFile);
            } finally {_refreshing=updating;}
            return;
        }
        bool previous=_refreshing;_refreshing=true;try{_profiles.Items.Clear();_profiles.Items.Add(new ProfileChoice(null));_profiles.Items.AddRange((_catalog?.Names??[]).Select(n=>new ProfileChoice(n)).Cast<object>().ToArray());_profiles.SelectedItem=_profiles.Items.Cast<ProfileChoice>().FirstOrDefault(p=>p.Name==_profileName)??_profiles.Items[0];if(_templateFile is not null)_blowDuration.Value=_catalog!.BlowAfterSensorMs(_templateFile);}finally{_refreshing=previous;}
    }
    private void SaveDraft() {
        if(_commonMode) {
            if(_canEditBindings&&(_saveCommon||CurrentBindings.Json()!=_commonBaseline))
                _commonDrafts[CommonKind]=new(_commonName,CurrentBindings);
            return;
        }
        if(_profileName is not null) {
            string json=MxlDataProfile.Read(ProfileJson).Json();
            if(json!=_catalog!.Read(_profileName))_catalog.Save(_profileName,json);
            if(_savedProfiles.TryGetValue(_profileName,out var saved)&&saved==json)_changedProfiles.Remove(_profileName);
            else _changedProfiles[_profileName]=json;
        } else {
            _loose[_templateFile??"Макет"]=(_bytes.ToArray(),ProfileJson);
        }
    }
    private void LoadModel(string? profileName) {
        _profileName=profileName;
        var physical=MxlFilePreview.ProfileFor(MxlDocument.Load(_bytes));
        if(_commonMode) {
            _editorMarker=ArticleTemplateCatalog.IsFor(_templateFile!,MarkerId.Roll)?MarkerId.Roll:
                ArticleTemplateCatalog.IsFor(_templateFile!,MarkerId.PalletSide1)?MarkerId.PalletSide1:_marker;
            var profile=_commonDrafts.GetValueOrDefault(CommonKind)??MxlProfileFiles.ReadForKind(_templateRoot,CommonKind);
            _hasCommon=profile is not null;
            _commonName=profile?.Name??DefaultCommonName;
            var data=profile is not null?profile.Data??new():
                profileName is not null?MxlDataProfile.Read(_catalog!.Read(profileName)):
                _loose.TryGetValue(_templateFile!,out var previous)?MxlDataProfile.Read(previous.Profile):new();
            _model=new(_bytes,JsonSerializer.Serialize(data.Apply(physical)),_shared);
            _commonBaseline=CurrentBindings.Json();
            _saveCommon=false;
            _newProfileName.Visible=false;
            _profiles.Visible=true;
            PopulateProfiles();
            return;
        }
        string json=profileName is not null?JsonSerializer.Serialize(MxlDataProfile.Read(_catalog!.Read(profileName)).Apply(physical)):
            _loose.TryGetValue(_templateFile??"Макет",out var draft)?draft.Profile:JsonSerializer.Serialize(physical);
        _model=new(_bytes,json,_shared);
        if(profileName is null)_savedLoose.TryAdd(_templateFile??"Макет",ProfileJson);
        PopulateProfiles();
    }
    private async Task ChangeTemplateAsync() {
        if(_refreshing||_templates.SelectedItem is not TemplateChoice choice)return;
        int version=++_templateVersion;
        _templateLoading=true;_printImage=null;_print.Enabled=false;UpdateApplyButton();
        try {
            SaveDraft();
            byte[] bytes;
            if(_loose.TryGetValue(choice.Name,out var draft))bytes=draft.Bytes;
            else {
                string path=choice.Path??throw new InvalidDataException("Макет недоступен.");
                if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("MXL должен иметь размер до 5 МБ.");
                bytes=await File.ReadAllBytesAsync(path,_stop.Token);
            }
            if(version!=_templateVersion||IsDisposed)return;
            _templateLoading=false;
            MxlDocument.Load(bytes);_bytes=bytes.ToArray();_templateFile=choice.Name;LoadModel(_commonMode?_catalog!.Assigned(choice.Name):_profileName);Populate();
            await Task.WhenAll(RefreshMediaAsync(),_articles.SelectedItem is ArticleChoice?ChooseArticleAsync():RenderAsync());
        }catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception ex){if(version==_templateVersion&&!IsDisposed){_canvas.ClearImage();_status.Text=ex.Message;}}
        finally {if(version==_templateVersion){_templateLoading=false;UpdateApplyButton();}}
    }
    private async Task ChangeProfileAsync() {
        if(_refreshing||_profiles.SelectedItem is not ProfileChoice choice)return;
        if(_commonMode) {
            if(!_canEditBindings||_hasCommon||_profiles.SelectedIndex==0||choice.Name is null)return;
            LoadModel(choice.Name);
            _saveCommon=true;
            Populate();
            await RenderAsync();
            return;
        }
        try{SaveDraft();LoadModel(choice.Name);Populate();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task CreateProfileAsync() {
        if(_commonMode) {
            if(!_canEditBindings)return;
            if(!_newProfileName.Visible) {
                _newProfileName.Text=_commonName;_profiles.Visible=false;_newProfileName.Visible=true;
                _newProfileName.Focus();_newProfileName.SelectAll();
                return;
            }
            try {
                string name=_newProfileName.Text.Trim();
                MxlDataProfiles.RequireName(name);
                _commonName=name;_saveCommon=true;
                _newProfileName.Visible=false;_profiles.Visible=true;PopulateProfiles();UpdateApplyButton();
            } catch(Exception ex){_status.Text=ex.Message;}
            return;
        }
        if(!_newProfileName.Visible) {
            _profiles.Visible=false;_newProfileName.Visible=true;_newProfileName.Focus();
            return;
        }
        try {
            string name=_newProfileName.Text.Trim();
            if(_catalog!.Names.Contains(name,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Профиль с таким именем уже существует.");
            SaveDraft();
            string json=MxlDataProfile.Read(ProfileJson).Json();
            _catalog.Save(name,json);_changedProfiles[name]=json;
            _newProfileName.Clear();_newProfileName.Visible=false;_profiles.Visible=true;
            LoadModel(name);Populate();await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private void SaveProfiles() {
        if(_commonMode) {
            foreach(var (marker,profile) in _commonDrafts)
                MxlProfileFiles.SaveForKind(_templateRoot,marker,profile.Name,profile.Data);
            _commonDrafts.Clear();
            _commonBaseline=CurrentBindings.Json();_saveCommon=false;
            _hasCommon=MxlProfileFiles.ReadForKind(_templateRoot,CommonKind) is not null;
            PopulateProfiles();
            return;
        }
        foreach(var (name,json) in _changedProfiles) {
            MxlProfileFiles.Save(_templateRoot,name,json);
            _savedProfiles[name]=json;
        }
        _changedProfiles.Clear();
        if(_profileName is null)_savedLoose[_templateFile??"Макет"]=ProfileJson;
    }
    private async Task DeleteCommonProfileAsync() {
        if(!_commonMode||!_canEditBindings||!_hasCommon)return;
        if(MessageBox.Show(this,$"Удалить привязки «{_commonName}»?","Удаление профиля",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        try {
            MxlProfileFiles.SaveForKind(_templateRoot,CommonKind,DefaultCommonName,null);
            _commonDrafts.Remove(CommonKind);
            LoadModel(null);Populate();await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private void ChangeBlowDuration() {
        if(_refreshing||_saveBlowDurations is null||_templateFile is null)return;
        _catalog!.SetBlowAfterSensorMs(_templateFile,(int)_blowDuration.Value);
        var timings=_catalog.Build().MxlTemplateBlowAfterSensorMs;
        _blowDurationsChanged=timings.Count!=_savedBlowDurations.Count||
            timings.Any(item=>_savedBlowDurations.GetValueOrDefault(item.Key)!=item.Value);
        UpdateApplyButton();
    }

    private void SaveBlowDurations() {
        if(!_blowDurationsChanged||_saveBlowDurations is null)return;
        var timings=_catalog!.Build().MxlTemplateBlowAfterSensorMs;
        _saveBlowDurations(timings);
        _savedBlowDurations=new(timings,StringComparer.OrdinalIgnoreCase);
        _blowDurationsChanged=false;
    }

    private bool HasChanges() {
        if(_mediaChanged)return true;
        if(_commonMode)return _aliasesChanged||_blowDurationsChanged||_commonDrafts.Count>0||_saveCommon||CurrentBindings.Json()!=_commonBaseline;
        if(_aliasesChanged||_blowDurationsChanged||_changedProfiles.Any(change=>change.Key!=_profileName))return true;
        if(_profileName is {} name)return _savedProfiles.GetValueOrDefault(name)!=MxlDataProfile.Read(ProfileJson).Json();
        return HasLooseChanges();
    }
    private bool HasLooseChanges()=>_savedLoose.GetValueOrDefault(_templateFile??"Макет")!=ProfileJson;
    private void UpdateApplyButton() {
        if(!IsDisposed)_apply.Enabled=_canEditBindings&&!_templateLoading&&_articleLoads==0&&HasChanges();
    }

    private async Task LoadArticlesAsync() {
        if(_articlesLoaded||IsDisposed)return;
        _articlesLoaded=true;var choices=new List<ArticleChoice>{new(_data?.Source==PreviewArticleSource.ErpCurrent?_data.Fields.GetValueOrDefault("ProductEKN"):null,_data?.Source==PreviewArticleSource.ErpCurrent?_data.Product.Name:"",PreviewArticleSource.ErpCurrent)};
        try {
            await foreach(var choice in ArticleChoice.ReadLocalAsync(_client,_stop.Token))choices.Add(choice);
        }catch(OperationCanceledException) when(_stop.IsCancellationRequested){return;}catch(Exception ex){_status.Text=ex.Message;_articlesLoaded=false;}
        if(IsDisposed)return;
        _refreshing=true;try {
            if(_data is {Source:PreviewArticleSource.Local} current&&current.Fields.GetValueOrDefault("ProductEKN") is {Length:>0} ekn&&!choices.Any(c=>c.Source==current.Source&&c.Ekn==ekn))choices.Add(new(ekn,current.Product.Name,current.Source));
            _articles.Items.Clear();_articles.Items.AddRange(choices.OrderBy(c=>c.Source==PreviewArticleSource.ErpCurrent?0:1).ThenBy(c=>c.Ekn,StringComparer.Ordinal).Cast<object>().ToArray());
            _articles.SelectedItem=_data is null?choices.FirstOrDefault(c=>c.Source==PreviewArticleSource.Local):choices.FirstOrDefault(c=>c.Source==_data.Source&&(c.Source==PreviewArticleSource.ErpCurrent||c.Ekn==_data.Fields.GetValueOrDefault("ProductEKN")));
        }finally{_refreshing=false;}
        if(_data is null&&_articles.SelectedItem is ArticleChoice)await ChooseArticleAsync();
    }
    private async Task ChooseArticleAsync() {
        if(_refreshing||_articles.SelectedItem is not ArticleChoice choice)return;
        var ct=_stop.Token;
        int version=_templateVersion;
        _articleLoads++;_apply.Enabled=_print.Enabled=false;_printImage=null;
        _data=null;RebuildTable();_computed.SetData(null);_canvas.ClearImage();_renderAgain=true;
        try {
            await _articleGate.WaitAsync(ct);
            try {
                if(version!=_templateVersion||!Equals(_articles.SelectedItem,choice))return;
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:_editorMarker,ProductEkn:choice.Source==PreviewArticleSource.Local?choice.Ekn:null,PreviewSource:choice.Source,PreviewTemplate:_templateFile),ct);
                if(IsDisposed||version!=_templateVersion||!Equals(_articles.SelectedItem,choice))return;
                if(!reply.Accepted||reply.ArticlePreview is null)throw new InvalidDataException(reply.Message);
                SaveDraft();
                _data=reply.ArticlePreview;
                string? assigned=_data.ProfileName;
                if(assigned is not null&&!_catalog!.Names.Contains(assigned,StringComparer.OrdinalIgnoreCase))assigned=null;
                if(!_commonMode&&!string.Equals(_profileName,assigned,StringComparison.OrdinalIgnoreCase)||
                    _commonMode&&!_hasCommon&&!_commonDrafts.ContainsKey(CommonKind)&&assigned is not null)
                    LoadModel(assigned);
                PopulateSources();_computed.SetData(_data.Fields);RebuildTable();SelectTarget();await RenderAsync();
            }finally{_articleGate.Release();}
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}catch(Exception ex){if(!IsDisposed&&version==_templateVersion&&Equals(_articles.SelectedItem,choice)){_data=null;RebuildTable();await RenderAsync();_status.Text=ex.Message;}}
        finally{_articleLoads--;UpdateApplyButton();UpdatePrintButton();}
    }
}
