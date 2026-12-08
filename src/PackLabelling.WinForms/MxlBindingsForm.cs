using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed partial class MxlBindingsForm:Form {
    private sealed record FieldChoice(string Name,string Caption,string Group="1С") {public override string ToString()=>Name.Length==0?"—":Group+" · "+Name+(Caption.Length==0?"":" — "+Caption);}
    private MxlBindingEditor _model = null!;
    private byte[] _bytes = [];
    private readonly EquipmentClient _client = null!;
    private readonly MarkerId _marker;
    private MarkerId _editorMarker;
    private readonly bool _preview,_shared,_requireNamedProfile;
    private readonly bool _commonMode,_canEditBindings;
    private ArticlePreviewData? _data;
    private readonly CancellationTokenSource _stop=new();
    private bool _refreshing,_rendering,_renderAgain;
    private bool _printing;
    private LabelPreviewImage? _printImage;
    private readonly Action<IReadOnlyDictionary<string,int>>? _saveBlowDurations;
    private readonly Action<IReadOnlyDictionary<string,string>>? _saveAliases;
    private readonly Dictionary<string,string> _aliases = null!;
    private bool _aliasesChanged;
    internal sealed record AppliedBindings(string ProfileJson,ArticlePreviewData? PreviewData,byte[] TemplateBytes,string? TemplateFile,EquipmentOptions? Catalog);
    internal AppliedBindings? Applied {get;private set;}
    internal string ProfileJson=>_model.ProfileJson;
    internal ArticlePreviewData? PreviewData=>_data is null?null:_model.ApplyTo(_data);
    internal byte[] TemplateBytes=>_bytes.ToArray();
    internal string? TemplateFile=>_templateFile;
    internal EquipmentOptions? CatalogResult=>_catalog?.Build();
    public MxlBindingsForm() => InitializeComponent();

    internal MxlBindingsForm(byte[] mxl,string? profileJson,EquipmentClient client,MarkerId marker,string caption,bool shared=false,ArticlePreviewData? data=null,bool preview=false,string? templateFile=null,EquipmentOptions? options=null,string? templateRoot=null,Action<IReadOnlyDictionary<string,int>>? saveBlowDurations=null,Action<IReadOnlyDictionary<string,string>>? saveAliases=null,bool readOnly=false,Action<IReadOnlyDictionary<string,WindowsMediaFormat>>? saveWindowsMedia=null) : this() {
        _canEditBindings=!readOnly&&(client.IsFormTest||WindowsRegistrySettings.IsAdministrator);
        _saveBlowDurations=_canEditBindings?saveBlowDurations:null;_saveAliases=_canEditBindings?saveAliases:null;
        _aliases=new(options?.ArticleFieldAliases??new(),StringComparer.Ordinal);
        _bytes=mxl.ToArray();_model=new(_bytes,profileJson,shared);_client=client;_marker=_editorMarker=marker;_preview=preview;_shared=shared;_requireNamedProfile=options is not null;_data=data;_templateFile=templateFile??(Path.GetExtension(caption).Equals(".mxl",StringComparison.OrdinalIgnoreCase)?caption:null);
        _commonMode=options is not null&&_templateFile is not null&&!client.IsFormTest;
        _deleteProfile.Visible=_commonMode&&_canEditBindings;
        if(_commonMode) {
            _newProfile.Text="Переименовать";
            _newProfile.Visible=_canEditBindings;
            _source.Enabled=_type.Enabled=_qrLevel.Enabled=_qrMargin.Enabled=_qrSource.Enabled=_computed.Enabled=_canEditBindings;
        }
        if(!_canEditBindings) {
            Text=_title.Text="Просмотр этикеток";
            _apply.Visible=_fonts.Visible=_tabs.Visible=_timing.Visible=false;
            _left.RowStyles[8].Height=0;
            _layout.SetColumnSpan(_left,2);
            _cancel.Text="Закрыть";
        }
        _blowDuration.Enabled=_saveBlowDurations is not null;
        _aliasTableColumn1.ReadOnly=_saveAliases is null;
        _aliasTable.CellEndEdit+=(_,e)=>{
            if(e.RowIndex<0||e.ColumnIndex!=1||_aliasTable.Rows[e.RowIndex].Tag is not string field)return;
            string alias=Convert.ToString(_aliasTable.Rows[e.RowIndex].Cells[1].Value)?.Trim()??"";
            if(alias.Any(char.IsControl)){_aliasTable.Rows[e.RowIndex].Cells[1].Value=_aliases.GetValueOrDefault(field);return;}
            if(alias.Length==0)_aliases.Remove(field);else _aliases[field]=alias;
            _aliasesChanged=true;PopulateSources(refreshAliases:false);RebuildTable();UpdateApplyButton();
        };
        InitializeCatalog(options,templateRoot);
        InitializeMedia(options,saveWindowsMedia);
        Populate();UpdateApplyButton();
        _targets.SelectedIndexChanged+=(_,_)=>SelectTarget();_source.SelectedIndexChanged+=async(_,_)=>await BindSelectedAsync();
        _type.SelectedIndexChanged+=async(_,_)=>{if(_refreshing)return;int type=_type.SelectedIndex;var target=Selected;if(target is null||(type==0)!=(target.Kind!=MxlBindingKind.Barcode)){var next=_model.Targets.FirstOrDefault(t=>(t.Kind==MxlBindingKind.Barcode)==(type>0));if(next is null){SelectTarget();return;}ChooseTarget(next);_refreshing=true;try{_type.SelectedIndex=type;}finally{_refreshing=false;}target=next;}if(_model.IsBound(target))await BindSelectedAsync();};
        _canvas.TargetSelected+=target=>{ChooseTarget(target);_canvas.Selected=target;_canvas.Invalidate();};
        _table.CurrentCellChanged+=(_,_)=>{
            if(!_refreshing&&_table.CurrentRow?.Tag is MxlBindingTarget target&&target!=Selected)
                ChooseTarget(target,syncTableSelection:false);
        };
        _remove.Click+=async(_,_)=>{if(Selected is not {} target)return;_model.Remove(target);RefreshTargets();await RenderAsync();};
        _qrLevel.SelectedIndexChanged+=async(_,_)=>await ChangeQrAsync();_qrMargin.ValueChanged+=async(_,_)=>await ChangeQrAsync();_qrSource.SelectedIndexChanged+=async(_,_)=>await ChangeQrAsync();
        _computed.Changed+=async()=>{try{_model.ConfigureComputedFields(_computed.Definitions);PopulateSources();RebuildTable();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}};
        _templates.SelectedIndexChanged+=async(_,_)=>await ChangeTemplateAsync();_profiles.SelectedIndexChanged+=async(_,_)=>await ChangeProfileAsync();_articles.SelectedIndexChanged+=async(_,_)=>await ChooseArticleAsync();_newProfile.Click+=async(_,_)=>await CreateProfileAsync();
        _newProfileName.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await CreateProfileAsync();}};
        _deleteProfile.Click+=async(_,_)=>await DeleteCommonProfileAsync();
        _blowDuration.ValueChanged+=(_,_)=>ChangeBlowDuration();
        _rotate.Click+=(_,_)=>_canvas.Rotate();
        _print.Click+=async(_,_)=>await PrintAsync();
        _fonts.Click+=async(_,_)=>await InstallFontsAsync();
        _cancel.Click+=(_,_)=>Close();
        _apply.Click+=(_,_)=>ApplyChanges();
        Load+=async(_,_)=>{await Task.WhenAll(RenderAsync(),RefreshMediaAsync());await LoadArticlesAsync();};
    }
    internal void ConfigureForSettingsTab() {
        TopLevel=false;
        FormBorderStyle=FormBorderStyle.None;
        MinimumSize=Size.Empty;
        Dock=DockStyle.Top;
        CancelButton=null;
        _cancel.Visible=false;
        _title.Visible=false;
        _layout.RowStyles[0].Height=0;
    }
    private MxlBindingTarget? Selected=>_targets.SelectedItem as MxlBindingTarget;
    private void Populate() {
        _refreshing=true;try {
            _qrLevel.SelectedIndex=_model.QrErrorCorrection switch{"L"=>0,"Q"=>2,"H"=>3,_=>1};_qrMargin.Value=_model.QrQuietZoneModules;
            PopulateSources();_computed.LoadDefinitions(_model.ComputedFields,_data?.Fields);
            _qrSource.Items.Clear();_qrSource.Items.Add(new FieldChoice("",""));foreach(FieldChoice field in _source.Items)if(field.Name.Length>0)_qrSource.Items.Add(field);
            _qrSource.SelectedItem=_qrSource.Items.Cast<FieldChoice>().FirstOrDefault(f=>f.Name==_model.QrErrorCorrectionField)??_qrSource.Items[0];
        }finally{_refreshing=false;}RefreshTargets();
    }
    private void PopulateSources(bool refreshAliases=true) {
        bool previous=_refreshing;_refreshing=true;try {
            string? selected=(_source.SelectedItem as FieldChoice)?.Name;_source.Items.Clear();_source.Items.Add(new FieldChoice("",""));
            var fields=ArticleFields.All.Select(f=>new FieldChoice(f.Name,f.Caption)).Concat(new[]{new FieldChoice("PRODUCT_CODE","Код продукта"),new FieldChoice("PRODUCT_NAME","Название продукта"),new FieldChoice("BatchNumber","Номер партии","Партия"),new FieldChoice("BatchDate","Дата партии","Партия"),new FieldChoice("BATCH","Партия"),new FieldChoice("BATCH_DATE","Дата партии"),new FieldChoice("BATCH_DATE_SHORT","Дата партии без века"),new FieldChoice("UNIT_NUMBER","Номер изделия"),new FieldChoice("LENGTH_M","Длина рулона"),new FieldChoice("ROLL_COUNT","Рулонов"),new FieldChoice("JOB_ID","Задание"),new FieldChoice("JOB_SEQUENCE","Номер задания"),new FieldChoice("УникКод","QR"),new FieldChoice(QrRules.VariablePartField,"","Приложение"),new FieldChoice(LogisticsRules.PayloadField,"","Приложение"),new FieldChoice(LogisticsRules.CaptionField,"","Приложение")})
                .Concat((_data is null?Enumerable.Empty<string>():_data.Fields.Keys).Select(n=>new FieldChoice(n,""))).Concat(_model.Targets.Where(_model.IsBound).Select(t=>new FieldChoice(_model.Source(t),"")))
                .Concat(new[]{new FieldChoice("QRErrorCorrection","Избыточность QR"),new FieldChoice(_model.QrErrorCorrectionField,"")}).Where(f=>f.Name.Length>0)
                .Where(f=>!_model.ComputedFields.ContainsKey(f.Name)).DistinctBy(f=>f.Name).OrderBy(f=>f.Name,StringComparer.Ordinal)
                .Concat(_model.ComputedFields.Keys.Order(StringComparer.Ordinal).Select(n=>new FieldChoice(n,"","Свои")));
            var choices=fields.Select(f=>_aliases.TryGetValue(f.Name,out var alias)?f with{Caption=alias}:f).ToArray();
            _source.Items.AddRange(choices.Cast<object>().ToArray());
            if(refreshAliases){
                _aliasTable.Rows.Clear();
                foreach(var choice in choices.Where(f=>f.Group!="Свои").Take(128)){
                    int row=_aliasTable.Rows.Add(choice.Name,_aliases.GetValueOrDefault(choice.Name)??"");
                    _aliasTable.Rows[row].Tag=choice.Name;
                }
            }_source.SelectedItem=_source.Items.Cast<FieldChoice>().FirstOrDefault(f=>f.Name==selected)??_source.Items[0];
        }finally{_refreshing=previous;}
    }
    private void RefreshTargets() {
        var selected=Selected;_refreshing=true;try {
            _targets.Items.Clear();var all=_model.Targets.DistinctBy(t=>(t.Kind,t.Name)).ToArray();
            bool barcode=selected?.Kind==MxlBindingKind.Barcode||selected is null&&_type.SelectedIndex>0;
            _targets.Items.AddRange(all.Where(t=>(t.Kind==MxlBindingKind.Barcode)==barcode).Cast<object>().ToArray());
            _targets.SelectedItem=selected is null?null:_targets.Items.Cast<MxlBindingTarget>().FirstOrDefault(t=>t==selected);
            if(_targets.SelectedIndex<0&&_targets.Items.Count>0)_targets.SelectedIndex=0;
            _canvas.Targets=_model.Targets;RebuildTable();
        }finally{_refreshing=false;}SelectTarget();
    }
    private void ChooseTarget(MxlBindingTarget target,bool syncTableSelection=true) {
        _refreshing=true;
        try {
            _targets.Items.Clear();
            _targets.Items.AddRange(_model.Targets.DistinctBy(t=>(t.Kind,t.Name))
                .Where(t=>(t.Kind==MxlBindingKind.Barcode)==(target.Kind==MxlBindingKind.Barcode)).Cast<object>().ToArray());
            _targets.SelectedItem=_targets.Items.Cast<MxlBindingTarget>().FirstOrDefault(t=>t.Kind==target.Kind&&t.Name==target.Name);
        } finally {_refreshing=false;}
        SelectTarget(syncTableSelection);
    }
    private void SelectTarget(bool syncTableSelection=true) {
        if(_refreshing)return;_refreshing=true;try {
            var target=Selected;_canvas.Selected=target;_canvas.Invalidate();_remove.Enabled=_canEditBindings&&target is not null&&_model.IsBound(target);
            string source=target is null||!_model.IsBound(target)?"":_model.Source(target);_source.SelectedItem=_source.Items.Cast<FieldChoice>().FirstOrDefault(f=>f.Name==source)??_source.Items[0];
            _type.SelectedIndex=target?.Kind!=MxlBindingKind.Barcode?0:!_model.IsBound(target)?Math.Max(1,_type.SelectedIndex):_model.Symbology(target) switch{"Ean13"=>2,"Code128"=>3,_=>1};
            if(syncTableSelection&&(_table.CurrentRow?.Tag as MxlBindingTarget)!=target) {
                var row=_table.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>row.Tag is MxlBindingTarget bound&&bound==target);
                _table.CurrentCell=row?.Cells[0];
                if(row is null)_table.ClearSelection();
            }
        }finally{_refreshing=false;}
    }
    private Dictionary<string,string> Values(){var values=_data is null?new Dictionary<string,string>():SubstitutionFields.Evaluate(_model.ComputedFields,_data.Fields,preview:true).Fields;QrRules.BindVariablePart(values);return values;}
    private void RebuildTable() {
        bool previous=_refreshing;_refreshing=true;try {
            int scroll=_table.FirstDisplayedScrollingRowIndex;_table.Rows.Clear();var values=Values();
            foreach(var target in _model.Targets.DistinctBy(t=>(t.Kind,t.Name)).Where(_model.IsBound)){string source=_model.Source(target);int i=_table.Rows.Add(target.Name,source,values.GetValueOrDefault(source,"—"));_table.Rows[i].Tag=target;}
            if(scroll>=0&&scroll<_table.Rows.Count)_table.FirstDisplayedScrollingRowIndex=scroll;
        }finally{_refreshing=previous;}
    }
    private async Task BindSelectedAsync() {
        if(!_canEditBindings||_refreshing||Selected is not {} target)return;
        try{string source=(_source.SelectedItem as FieldChoice)?.Name??"";if(source.Length==0)_model.Remove(target);else {
            if(target.Kind==MxlBindingKind.Barcode&&_type.SelectedIndex is 1 or 3&&
                source!=_model.Source(target)&&source!="УникКод"&&source!=LogisticsRules.PayloadField)
                throw new InvalidDataException("Для этого кода выберите генерируемое значение.");
            _model.Bind(target,source,_type.SelectedIndex switch{2=>"Ean13",3=>"Code128",_=>"Qr"});
        }RebuildTable();SelectTarget();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task ChangeQrAsync(){if(_refreshing||!_canEditBindings)return;try{_model.ConfigureQr(_qrLevel.SelectedIndex switch{0=>"L",2=>"Q",3=>"H",_=>"M"},(_qrSource.SelectedItem as FieldChoice)?.Name??"",(int)_qrMargin.Value);await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}}
    private async Task RenderAsync() {
        if(IsDisposed)return;_renderAgain=true;_printImage=null;_print.Enabled=false;if(_rendering)return;_rendering=true;UpdateApplyButton();
        try {
            do {
                _renderAgain=false;var bytes=_bytes.ToArray();string profile=ProfileJson;var data=_data;var ct=_stop.Token;
                try {
                    var image=await Task.Run(()=>new MxlBindingEditor(bytes,profile,_shared).Render(data,ct),ct);
                    if(IsDisposed)return;
                    if(_renderAgain)continue;
                    if(_templateLoading)break;
                    int dpi=data is null?203:MxlFilePreview.ProfileFor(MxlDocument.Load(bytes)).Dpi;
                    _printImage=new(new(Guid.NewGuid(),_editorMarker,_templateFile??"",data?.Product.Code??"","",0,DateTimeOffset.UtcNow,
                        image.Raster.Width,image.Raster.Height,dpi,0,"MXL",[],"",LabelIdentity.Hash(image.Png)),image.Png);
                    _canvas.ShowImage(image.Png);
                    _status.Text=image.Warnings.FirstOrDefault(warning=>warning.StartsWith("Шрифт ",StringComparison.Ordinal))??"";
                }
                catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                catch(Exception ex){if(!IsDisposed){_canvas.ClearImage();_status.Text=ex.Message;}}
            }while(_renderAgain&&!IsDisposed);
        }finally{_rendering=false;UpdatePrintButton();UpdateApplyButton();}
    }
    private void UpdatePrintButton() {
        if(!IsDisposed)_print.Enabled=_printImage is not null&&!_rendering&&!_printing&&!_templateLoading&&_articleLoads==0&&(_articles.SelectedItem is not ArticleChoice||_data is not null);
    }
    private async Task PrintAsync() {
        if(_printImage is not {} image||!_print.Enabled)return;
        _printing=true;_print.Enabled=false;
        try {
            var error=await ConfiguredPreviewPrinting.PrintAsync(this,_client,image with{Info=image.Info with{WindowsMedia=SelectedMedia}},image.Info.Dpi,_stop.Token);
            if(!IsDisposed)_status.Text=error??"";
        }
        finally{_printing=false;UpdatePrintButton();}
    }
    private async Task InstallFontsAsync() {
        _fonts.Enabled=false;
        try {
            var profile=JsonSerializer.Deserialize<LabelProfile>(ProfileJson,WireJson.Options)!;
            var status=await WindowsLabelFonts.InstallForTemplateAsync(this,_bytes.ToArray(),profile);
            await RenderAsync();
            if(!IsDisposed&&status is not null)_status.Text=status;
        } finally {if(!IsDisposed)_fonts.Enabled=true;}
    }
    private void ApplyChanges() {
        if(!_canEditBindings||!HasChanges())return;
        try {
            if(!_commonMode&&_requireNamedProfile&&_profileName is null&&HasLooseChanges())
                throw new InvalidOperationException("Выберите или создайте профиль.");
            _computed.ValidateDefinitions();
            _model.ConfigureComputedFields(_computed.Definitions);
            if(!_preview)_model.ValidateForPrinting();
            SaveDraft();
            SaveProfiles();
            SaveBlowDurations();
            SaveMedia();
            if(_aliasesChanged){_saveAliases?.Invoke(_aliases);_aliasesChanged=false;}
            Applied=new(ProfileJson,PreviewData,TemplateBytes,TemplateFile,CatalogResult);
            _status.Text="";UpdateApplyButton();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    internal async Task CheckEditorAsync() {
        await RenderAsync();if(_apply.Enabled)throw new InvalidOperationException("A clean profile can be applied.");foreach(var size in new[]{new Size(1000,780),new Size(1280,880),new Size(1600,1000)}){ClientSize=size;PerformLayout();_layout.PerformLayout();LayoutAudit.Check(_layout);_canvas.CheckTargetSelection();}
        var target=_model.Targets.First(t=>t.Kind==MxlBindingKind.Parameter);ChooseTarget(target);_source.SelectedItem=_source.Items.Cast<FieldChoice>().Single(f=>f.Name=="PRODUCT_NAME");await BindSelectedAsync();
        if(_model.Source(target)!="PRODUCT_NAME"||_source.DropDownStyle!=ComboBoxStyle.DropDownList||!_table.ReadOnly)throw new InvalidOperationException("Visual dropdown did not commit a unique binding.");
        var other=_model.Targets.First(t=>t.Kind!=target.Kind||t.Name!=target.Name);
        ChooseTarget(other);
        var clicked=_table.Rows.Cast<DataGridViewRow>().Single(row=>row.Tag is MxlBindingTarget bound&&bound==target).Cells[1];
        string profile=ProfileJson;
        _table.CurrentCell=clicked;
        if(_table.CurrentCell!=clicked||Selected!=target||_canvas.Selected!=target||ProfileJson!=profile)
            throw new InvalidOperationException("Selecting a binding row did not retain its cell, preview or binding data.");
        if(_data is not null){_model.ConfigureComputedFields(new Dictionary<string,string>{{"ОписаниеДляПревью","{ProductCategory}, линия 12"}});_computed.LoadDefinitions(_model.ComputedFields,_data.Fields);PopulateSources();ChooseTarget(target);_source.SelectedItem=_source.Items.Cast<FieldChoice>().Single(f=>f.Name=="ОписаниеДляПревью");await BindSelectedAsync();if(_model.Source(target)!="ОписаниеДляПревью"||PreviewData?.Product!=_data.Product)throw new InvalidOperationException("Computed source or article selection was lost.");}
        using(var custom=new CustomFieldsForm(_model.ComputedFields,_data?.Fields))custom.CheckEditing();
        await LoadArticlesAsync();if(_client.IsFormTest&&_articles.Items.Count<235)throw new InvalidOperationException("Article dropdown omitted catalog pages.");
        if(_client.IsFormTest){_articles.SelectedItem=_articles.Items.Cast<ArticleChoice>().First(a=>a.Ekn=="000101");await ChooseArticleAsync();if(_data?.Product.Code!="000101")throw new InvalidOperationException("Article dropdown did not read selected facts.");}
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while(_articleLoads>0)await Task.Delay(20,deadline.Token);
        if(!_apply.Enabled)throw new InvalidOperationException("Profile changes did not enable Apply.");
        ApplyChanges();
        if(_apply.Enabled||Applied?.PreviewData?.Fields.GetValueOrDefault("ProductEKN")!="000101"||DialogResult!=DialogResult.None||IsDisposed)
            throw new InvalidOperationException("Apply did not retain the selected article and leave the editor open.");
    }
    internal async Task SaveScreenshotsAsync(string directory) {
        Show();await RenderAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while(_rendering||_articleLoads>0)await Task.Delay(20,deadline.Token);
        Theme.Apply(this);
        ClientSize=new(1280,880);
        _layout.Dock=DockStyle.None;_layout.SetBounds(0,0,1280,880);_layout.PerformLayout();Refresh();Directory.CreateDirectory(directory);
        foreach(var button in new[]{_rotate,_newProfile}) {
            LayoutAudit.Check(button.Parent!);
            if(button.Height<36)throw new InvalidOperationException("MXL editor toolbar action is clipped.");
        }
        void Save(string name){using var bitmap=new Bitmap(_layout.Width,_layout.Height);_layout.DrawToBitmap(bitmap,new Rectangle(Point.Empty,_layout.Size));bitmap.Save(Path.Combine(directory,name),System.Drawing.Imaging.ImageFormat.Png);}
        Save("mxl-bindings-form.png");if(_layout.GetControlFromPosition(1,1) is TabControl tabs){tabs.SelectedIndex=1;Refresh();Save("mxl-custom-fields.png");tabs.SelectedIndex=0;}_layout.Dock=DockStyle.Fill;Hide();
    }
    protected override void Dispose(bool disposing){if(disposing&&!IsDisposed){_stop.Cancel();_stop.Dispose();}base.Dispose(disposing);}
}
