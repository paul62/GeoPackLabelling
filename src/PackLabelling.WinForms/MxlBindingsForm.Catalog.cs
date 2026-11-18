using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed partial class MxlBindingsForm {
    private sealed record TemplateChoice(string Name,string? Path){public override string ToString()=>Name;}
    private sealed record ProfileChoice(string? Name){public override string ToString()=>Name??"Текущий";}
    private sealed record ArticleChoice(string? Ekn,string Name,PreviewArticleSource Source){public override string ToString()=>Source==PreviewArticleSource.ErpCurrent?(Ekn is null?"ERP · Текущая продукция":"ERP · "+Ekn+" · "+Name):Ekn+" · "+Name;}
    private MxlDataProfileCatalog? _catalog;
    private string _templateRoot="";
    private string? _templateFile,_profileName;
    private readonly Dictionary<string,(byte[] Bytes,string Profile)> _loose=new(StringComparer.OrdinalIgnoreCase);
    private bool _articlesLoaded;
    private int _articleLoads;
    private readonly SemaphoreSlim _articleGate=new(1,1);
    private void InitializeCatalog(EquipmentOptions? options,string? root) {
        if(options is null&&!_client.IsFormTest)try{options=new WindowsRegistrySettings().Read()?.Application;}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Security.Cryptography.CryptographicException or JsonException){_status.Text=ex.Message;}
        _catalog=new(options??new());_templateRoot=Path.GetFullPath(root??(options is null?TemplateStorage.SharedDirectory:TemplateStorage.Resolve(options,Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service")))));
        _loose[_templateFile??"Макет"]=(_bytes.ToArray(),ProfileJson);
        _refreshing=true;try {
            _templates.Items.Add(new TemplateChoice(_templateFile??"Макет",null));
            if(Directory.Exists(_templateRoot))foreach(string path in Directory.EnumerateFiles(_templateRoot,"*.mxl",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)) {
                string name=Path.GetRelativePath(_templateRoot,path);if(!string.Equals(name,_templateFile,StringComparison.OrdinalIgnoreCase))_templates.Items.Add(new TemplateChoice(name,path));
            }
            _templates.SelectedIndex=0;_profileName=_templateFile is null?null:_catalog.Assigned(_templateFile);PopulateProfiles();
        }finally{_refreshing=false;}
    }
    private void PopulateProfiles() {
        bool previous=_refreshing;_refreshing=true;try{_profiles.Items.Clear();_profiles.Items.Add(new ProfileChoice(null));_profiles.Items.AddRange((_catalog?.Names??[]).Select(n=>new ProfileChoice(n)).Cast<object>().ToArray());_profiles.SelectedItem=_profiles.Items.Cast<ProfileChoice>().FirstOrDefault(p=>p.Name==_profileName)??_profiles.Items[0];}finally{_refreshing=previous;}
    }
    private void SaveDraft() {
        if(_profileName is not null)_catalog!.Save(_profileName,MxlDataProfile.Read(ProfileJson).Json());
        _loose[_templateFile??"Макет"]=(_bytes.ToArray(),ProfileJson);
    }
    private void LoadModel(string? profileName) {
        _profileName=profileName;
        var physical=MxlFilePreview.ProfileFor(MxlDocument.Load(_bytes));
        string json=profileName is not null?JsonSerializer.Serialize(MxlDataProfile.Read(_catalog!.Read(profileName)).Apply(physical)):
            _loose.TryGetValue(_templateFile??"Макет",out var draft)?draft.Profile:JsonSerializer.Serialize(physical);
        _model=new(_bytes,json,_shared);PopulateProfiles();Populate();
    }
    private async Task ChangeTemplateAsync() {
        if(_refreshing||_templates.SelectedItem is not TemplateChoice choice)return;
        try {
            SaveDraft();
            byte[] bytes;
            if(_loose.TryGetValue(choice.Name,out var draft))bytes=draft.Bytes;
            else {
                string path=choice.Path??throw new InvalidDataException("Макет недоступен.");
                if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("MXL должен иметь размер до 5 МБ.");
                bytes=await File.ReadAllBytesAsync(path,_stop.Token);
            }
            MxlDocument.Load(bytes);_bytes=bytes.ToArray();_templateFile=choice.Name;LoadModel(_catalog!.Assigned(choice.Name));
            if(_articles.SelectedItem is ArticleChoice)await ChooseArticleAsync();else await RenderAsync();
        }catch(OperationCanceledException) when(_stop.IsCancellationRequested){}catch(Exception ex){_canvas.ClearImage();_status.Text=ex.Message;}
    }
    private async Task ChangeProfileAsync() {
        if(_refreshing||_profiles.SelectedItem is not ProfileChoice choice)return;
        try{SaveDraft();if(_templateFile is not null&&Path.GetExtension(_templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase)){if(choice.Name is null)_catalog!.Unassign(_templateFile);else _catalog!.Assign(_templateFile,choice.Name);}LoadModel(choice.Name);await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private void ManageProfiles() {
        try {
            SaveDraft();using var editor=new MxlDataProfilesForm(_catalog!.Build(),_templates.Items.Cast<TemplateChoice>().Select(t=>t.Name).ToArray(),_templateRoot,_client);
            editor.ShowDialog(this);
            if(editor.Applied is not {} result)return;
            _catalog=new(result);LoadModel(_templateFile is null?null:_catalog.Assigned(_templateFile));_ = RenderAsync();
        }catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task LoadArticlesAsync() {
        if(_articlesLoaded||IsDisposed)return;
        _articlesLoaded=true;var choices=new List<ArticleChoice>{new(_data?.Source==PreviewArticleSource.ErpCurrent?_data.Fields.GetValueOrDefault("ProductEKN"):null,_data?.Source==PreviewArticleSource.ErpCurrent?_data.Product.Name:"",PreviewArticleSource.ErpCurrent)};
        try {
            int offset=0;
            while(true) {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:offset,PageSize:100),_stop.Token);
                if(!reply.Accepted||reply.Articles is not {} page)throw new InvalidDataException(reply.Message);
                int column(string name)=>Array.IndexOf(page.Columns,name);
                foreach(var row in page.Rows){string val(string key){int i=column(key);return i>=0&&i<row.Length?row[i]??"":"";}string ekn=val("ProductEKN").Trim();if(ekn.Length>0)choices.Add(new(ekn,string.Join(" ",new[]{val("ProductCategory"),val("ProductMark"),val("ProductType")}.Where(s=>s.Length>0)),PreviewArticleSource.Local));}
                offset+=page.Rows.Length;if(offset>=page.Total||page.Rows.Length==0)break;
            }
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
        _articleLoads++;_apply.Enabled=false;_data=null;RebuildTable();_computed.SetData(null);_canvas.ClearImage();_renderAgain=true;
        try {
            await _articleGate.WaitAsync(ct);
            try {
                if(!Equals(_articles.SelectedItem,choice))return;
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:_marker,ProductEkn:choice.Source==PreviewArticleSource.Local?choice.Ekn:null,PreviewSource:choice.Source,PreviewTemplate:_templateFile),ct);
                if(IsDisposed||!Equals(_articles.SelectedItem,choice))return;
                if(!reply.Accepted||reply.ArticlePreview is null)throw new InvalidDataException(reply.Message);
                _data=reply.ArticlePreview;PopulateSources();_computed.SetData(_data.Fields);RebuildTable();SelectTarget();await RenderAsync();
            }finally{_articleGate.Release();}
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}catch(Exception ex){if(!IsDisposed){_data=null;RebuildTable();await RenderAsync();_status.Text=ex.Message;}}
        finally{_articleLoads--;if(!IsDisposed&&!_rendering)_apply.Enabled=_articleLoads==0;}
    }
}
