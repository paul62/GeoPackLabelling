using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed partial class MxlBindingsForm:Form {
    private sealed record FieldChoice(string Name,string Caption,string Group="1С") {public override string ToString()=>Name.Length==0?"—":Group+" · "+Name+(Caption.Length==0?"":" — "+Caption);}
    private MxlBindingEditor _model;
    private byte[] _bytes;
    private readonly EquipmentClient _client;
    private readonly MarkerId _marker;
    private readonly bool _preview,_shared,_requireNamedProfile;
    private ArticlePreviewData? _data;
    private readonly CancellationTokenSource _stop=new();
    private bool _refreshing,_rendering,_renderAgain;
    private readonly MxlBindingCanvas _canvas=new(){Dock=DockStyle.Fill};
    private readonly ComboBox _targets=Choice(),_source=Choice(),_type=Choice(),_qrLevel=Choice(),_qrSource=Choice();
    private readonly ComboBox _templates=Choice(),_profiles=Choice(),_articles=Choice();
    private readonly NumericUpDown _qrMargin=new(){Dock=DockStyle.Fill,Minimum=0,Maximum=16,Value=4,Font=Theme.ActionFont};
    private readonly Button _remove=Small("Убрать привязку"),_apply=Small("Применить"),_cancel=Small("Закрыть"),_newProfile=Small("Новый"),_rotate=Small("Повернуть ↻");
    private readonly NumericUpDown _blowDuration=new(){Dock=DockStyle.Fill,Minimum=0,Maximum=10000,Increment=10,Font=Theme.ActionFont};
    private readonly Action<IReadOnlyDictionary<string,int>>? _saveBlowDurations;
    private readonly Action<IReadOnlyDictionary<string,string>>? _saveAliases;
    private readonly Dictionary<string,string> _aliases;
    private readonly DataGridView _aliasTable=new(){Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.ActionFont};
    private bool _aliasesChanged;
    private readonly TextBox _newProfileName=new(){Dock=DockStyle.Fill,Font=Theme.ActionFont,Visible=false,MaxLength=128,PlaceholderText="Имя профиля"};
    private readonly Label _status=Theme.Label("",14);
    private readonly ComputedFieldsPanel _computed=new();
    private readonly DataGridView _table=new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(15),RowTemplate={Height=40},ColumnHeadersHeight=38,ScrollBars=ScrollBars.Vertical};
    private readonly TableLayoutPanel _layout=new(){Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Padding=new(16)};
    internal sealed record AppliedBindings(string ProfileJson,ArticlePreviewData? PreviewData,byte[] TemplateBytes,string? TemplateFile,EquipmentOptions? Catalog);
    internal AppliedBindings? Applied {get;private set;}
    internal string ProfileJson=>_model.ProfileJson;
    internal ArticlePreviewData? PreviewData=>_data is null?null:_model.ApplyTo(_data);
    internal byte[] TemplateBytes=>_bytes.ToArray();
    internal string? TemplateFile=>_templateFile;
    internal EquipmentOptions? CatalogResult=>_catalog?.Build();
    private static ComboBox Choice()=>new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.ActionFont,IntegralHeight=false,DropDownHeight=280};
    private static Button Small(string text){var button=Theme.Button(text);button.Size=new(144,36);return button;}
    private static Label Caption(string text){var label=Theme.Label(text,15);label.Dock=DockStyle.Fill;return label;}
    internal MxlBindingsForm(byte[] mxl,string? profileJson,EquipmentClient client,MarkerId marker,string caption,bool shared=false,ArticlePreviewData? data=null,bool preview=false,string? templateFile=null,EquipmentOptions? options=null,string? templateRoot=null,Action<IReadOnlyDictionary<string,int>>? saveBlowDurations=null,Action<IReadOnlyDictionary<string,string>>? saveAliases=null) {
        _saveBlowDurations=saveBlowDurations;_saveAliases=saveAliases;
        _aliases=new(options?.ArticleFieldAliases??new(),StringComparer.Ordinal);
        _bytes=mxl.ToArray();_model=new(_bytes,profileJson,shared);_client=client;_marker=marker;_preview=preview;_shared=shared;_requireNamedProfile=options is not null;_data=data;_templateFile=templateFile??(Path.GetExtension(caption).Equals(".mxl",StringComparison.OrdinalIgnoreCase)?caption:null);
        Text="Редактор привязок MXL";AutoScaleMode=AutoScaleMode.None;ClientSize=new(1280,880);MinimumSize=new(1000,780);StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Canvas;
        _layout.ColumnStyles.Add(new(SizeType.Percent,47));_layout.ColumnStyles.Add(new(SizeType.Percent,53));_layout.RowStyles.Add(new(SizeType.Absolute,52));_layout.RowStyles.Add(new(SizeType.Percent,100));_layout.RowStyles.Add(new(SizeType.Absolute,56));
        var header=new Panel{Dock=DockStyle.Fill,BackColor=Theme.Header,Padding=new(16,0,16,0),Margin=new(0,0,0,8)};var title=Theme.Label("Редактор привязок MXL",20,true);title.Dock=DockStyle.Fill;title.ForeColor=Color.White;header.Controls.Add(title);_layout.Controls.Add(header,0,0);_layout.SetColumnSpan(header,2);
        var left=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=10,Padding=new(0,0,12,0)};
        foreach(int height in new[]{44,-1,24,38,24,38,24,44,36,32})left.RowStyles.Add(new(height<0?SizeType.Percent:SizeType.Absolute,height<0?100:height));
        var toolbar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};toolbar.ColumnStyles.Add(new(SizeType.Percent,100));toolbar.ColumnStyles.Add(new(SizeType.Absolute,144));toolbar.RowStyles.Add(new(SizeType.Percent,100));toolbar.Controls.Add(Caption("Предпросмотр"),0,0);_rotate.Dock=DockStyle.Fill;toolbar.Controls.Add(_rotate,1,0);
        left.Controls.Add(toolbar,0,0);left.Controls.Add(_canvas,0,1);left.Controls.Add(Caption("Макет"),0,2);left.Controls.Add(_templates,0,3);left.Controls.Add(Caption("EKN"),0,4);left.Controls.Add(_articles,0,5);left.Controls.Add(Caption("Профиль подстановки"),0,6);
        var profileRow=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        profileRow.ColumnStyles.Add(new(SizeType.Percent,100));
        profileRow.ColumnStyles.Add(new(SizeType.Absolute,110));
        profileRow.RowStyles.Add(new(SizeType.Percent,100));
        var profileInput=new Panel{Dock=DockStyle.Fill};
        profileInput.Controls.AddRange([_profiles,_newProfileName]);
        _newProfileName.BringToFront();
        profileRow.Controls.Add(profileInput,0,0);
        _newProfile.Dock=DockStyle.Fill;
        profileRow.Controls.Add(_newProfile,1,0);
        left.Controls.Add(profileRow,0,7);
        {
            _blowDuration.Enabled=_saveBlowDurations is not null;
            var timing=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
            timing.ColumnStyles.Add(new(SizeType.Percent,100));
            timing.ColumnStyles.Add(new(SizeType.Absolute,120));
            timing.Controls.Add(Caption("Длительность поддува, мс"),0,0);
            timing.Controls.Add(_blowDuration,1,0);
            left.Controls.Add(timing,0,8);
        }
        _status.Dock=DockStyle.Fill;_status.ForeColor=Theme.Red;left.Controls.Add(_status,0,9);_layout.Controls.Add(left,0,1);
        var tabs=new TabControl{Dock=DockStyle.Fill,Font=Theme.ActionFont};var bindings=new TabPage("Привязки"){BackColor=Theme.Canvas};var custom=new TabPage("Параметры подстановки"){BackColor=Theme.Canvas};var aliases=new TabPage("Псевдонимы"){BackColor=Theme.Canvas};
        tabs.TabPages.AddRange([bindings,custom,aliases]);custom.Controls.Add(_computed);aliases.Controls.Add(_aliasTable);
        _aliasTable.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Поле",ReadOnly=true});
        _aliasTable.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Псевдоним",MaxInputLength=128,ReadOnly=_saveAliases is null});
        _aliasTable.CellEndEdit+=(_,e)=>{
            if(e.RowIndex<0||e.ColumnIndex!=1||_aliasTable.Rows[e.RowIndex].Tag is not string field)return;
            string alias=Convert.ToString(_aliasTable.Rows[e.RowIndex].Cells[1].Value)?.Trim()??"";
            if(alias.Any(char.IsControl)){_aliasTable.Rows[e.RowIndex].Cells[1].Value=_aliases.GetValueOrDefault(field);return;}
            if(alias.Length==0)_aliases.Remove(field);else _aliases[field]=alias;
            _aliasesChanged=true;PopulateSources(refreshAliases:false);RebuildTable();UpdateApplyButton();
        };
        var right=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new(8)};right.RowStyles.Add(new(SizeType.Absolute,338));right.RowStyles.Add(new(SizeType.Absolute,30));right.RowStyles.Add(new(SizeType.Percent,100));
        var settings=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=10,Padding=new(8),BackColor=Theme.Widget};settings.ColumnStyles.Add(new(SizeType.Percent,50));settings.ColumnStyles.Add(new(SizeType.Percent,50));
        foreach(int height in new[]{24,36,24,36,24,36,24,36,24,42})settings.RowStyles.Add(new(SizeType.Absolute,height));
        void Full(Control control,int row){settings.Controls.Add(control,0,row);settings.SetColumnSpan(control,2);}
        Full(Caption("Тип привязки"),0);Full(_type,1);Full(Caption("Параметр / область макета"),2);Full(_targets,3);Full(Caption("Источник значения"),4);Full(_source,5);
        settings.Controls.Add(Caption("Избыточность QR"),0,6);settings.Controls.Add(Caption("Отступ QR, модулей"),1,6);settings.Controls.Add(_qrLevel,0,7);settings.Controls.Add(_qrMargin,1,7);
        Full(Caption("Избыточность из 1С"),8);
        var last=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2};last.ColumnStyles.Add(new(SizeType.Percent,100));last.ColumnStyles.Add(new(SizeType.Absolute,168));_qrSource.AccessibleName="Поле 1С для избыточности QR";last.Controls.Add(_qrSource,0,0);_remove.Dock=DockStyle.Fill;last.Controls.Add(_remove,1,0);Full(last,9);
        right.Controls.Add(settings,0,0);right.Controls.Add(Caption("Настроенные привязки"),0,1);right.Controls.Add(_table,0,2);bindings.Controls.Add(right);_layout.Controls.Add(tabs,1,1);
        _table.Columns.Add("target","Параметр макета");_table.Columns.Add("source","Источник");_table.Columns.Add("value","Значение артикула");
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Padding=new(0,8,0,0)};footer.Controls.AddRange([_cancel,_apply]);_layout.Controls.Add(footer,0,2);_layout.SetColumnSpan(footer,2);Controls.Add(_layout);
        _type.Items.AddRange(["Текст","QR","EAN-13","Code 128"]);_qrLevel.Items.AddRange(["L · 7%","M · 15%","Q · 25%","H · 30%"]);
        InitializeCatalog(options,templateRoot);Populate();UpdateApplyButton();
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
        _blowDuration.ValueChanged+=(_,_)=>ChangeBlowDuration();
        _rotate.Click+=(_,_)=>_canvas.Rotate();
        _cancel.Click+=(_,_)=>Close();CancelButton=_cancel;
        _apply.Click+=(_,_)=>ApplyChanges();
        Shown+=async(_,_)=>{await RenderAsync();await LoadArticlesAsync();};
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
            var target=Selected;_canvas.Selected=target;_canvas.Invalidate();_remove.Enabled=target is not null&&_model.IsBound(target);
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
        if(_refreshing||Selected is not {} target)return;
        try{string source=(_source.SelectedItem as FieldChoice)?.Name??"";if(source.Length==0)_model.Remove(target);else {
            if(target.Kind==MxlBindingKind.Barcode&&_type.SelectedIndex is 1 or 3&&
                source!=_model.Source(target)&&source!="УникКод"&&source!=LogisticsRules.PayloadField)
                throw new InvalidDataException("Для этого кода выберите генерируемое значение.");
            _model.Bind(target,source,_type.SelectedIndex switch{2=>"Ean13",3=>"Code128",_=>"Qr"});
        }RebuildTable();SelectTarget();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task ChangeQrAsync(){if(_refreshing)return;try{_model.ConfigureQr(_qrLevel.SelectedIndex switch{0=>"L",2=>"Q",3=>"H",_=>"M"},(_qrSource.SelectedItem as FieldChoice)?.Name??"",(int)_qrMargin.Value);await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}}
    private async Task RenderAsync() {
        if(IsDisposed)return;_renderAgain=true;if(_rendering)return;_rendering=true;UpdateApplyButton();
        try {
            do {
                _renderAgain=false;var bytes=_bytes.ToArray();string profile=ProfileJson;var data=_data;var ct=_stop.Token;
                try{var image=await Task.Run(()=>new MxlBindingEditor(bytes,profile,_shared).Render(data,ct),ct);if(IsDisposed)return;if(_renderAgain)continue;_canvas.ShowImage(image.Png);_status.Text="";}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                catch(Exception ex){if(!IsDisposed){_canvas.ClearImage();_status.Text=ex.Message;}}
            }while(_renderAgain&&!IsDisposed);
        }finally{_rendering=false;UpdateApplyButton();}
    }
    private void ApplyChanges() {
        if(!HasChanges())return;
        try {
            if(_requireNamedProfile&&_profileName is null&&HasLooseChanges())
                throw new InvalidOperationException("Выберите или создайте профиль.");
            _computed.ValidateDefinitions();
            _model.ConfigureComputedFields(_computed.Definitions);
            if(!_preview)_model.ValidateForPrinting();
            SaveDraft();
            SaveProfiles();
            SaveBlowDurations();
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
