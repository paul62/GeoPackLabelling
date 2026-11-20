using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class MxlDataProfilesForm:Form {
    private MxlDataProfileCatalog _catalog;
    private readonly EquipmentClient _client;
    private readonly string _root;
    private readonly ListBox _profiles=new(){Dock=DockStyle.Fill,Font=Theme.Font(18)};
    private readonly TextBox _name=new(){Dock=DockStyle.Fill,Font=Theme.Font(18),PlaceholderText="Имя профиля",MaxLength=128};
    private readonly DataGridView _rules=Grid(),_templates=Grid();
    private readonly ComboBox _qr=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(18),Width=200};
    private readonly ComboBox _qrField=new(){Font=Theme.Font(18),Width=220,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly NumericUpDown _qrMargin=new(){Font=Theme.Font(18),Width=100,Minimum=0,Maximum=16,Value=4};
    private readonly Label _status=Theme.Label("",17);
    private string? _editing;private bool _loading;
    internal EquipmentOptions? Applied {get;private set;}
    internal MxlDataProfilesForm(EquipmentOptions options,string[] templates,string root,EquipmentClient client) {
        _catalog=new(options);_root=Path.GetFullPath(root)+Path.DirectorySeparatorChar;_client=client;
        Text="Общие профили замены данных · MXL";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        ClientSize=new(1280,820);MinimumSize=new(1000,650);StartPosition=FormStartPosition.CenterParent;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Padding=new(12)};
        layout.ColumnStyles.Add(new(SizeType.Absolute,270));layout.ColumnStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,70));layout.RowStyles.Add(new(SizeType.Absolute,64));
        var left=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4};
        left.RowStyles.Add(new(SizeType.Absolute,44));left.RowStyles.Add(new(SizeType.Percent,100));left.RowStyles.Add(new(SizeType.Absolute,40));left.RowStyles.Add(new(SizeType.Absolute,128));
        left.Controls.Add(Theme.Label("ПРОФИЛИ ДАННЫХ",20),0,0);left.Controls.Add(_profiles,0,1);left.Controls.Add(_name,0,2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true};
        foreach(var (text,action) in new (string,Action)[]{("СОЗДАТЬ",()=>Create(false)),("КОПИЯ",()=>Create(true)),("ПЕРЕИМЕНОВАТЬ",Rename),("УДАЛИТЬ",Delete)}) {
            var button=Theme.Button(text);button.Font=Theme.Font(15);button.Size=new(120,50);button.Click+=(_,_)=>Run(action);actions.Controls.Add(button);
        }
        left.Controls.Add(actions,0,3);layout.Controls.Add(left,0,0);
        var tabs=new TabControl{Dock=DockStyle.Fill,Font=Theme.Font(18)};
        var rules=new TabPage("Замена данных");var assignments=new TabPage("Макеты → профиль");tabs.TabPages.AddRange([rules,assignments]);
        var editing=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};editing.RowStyles.Add(new(SizeType.Absolute,140));editing.RowStyles.Add(new(SizeType.Percent,100));
        var qrPanel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true};
        var qrCaption=Theme.Label("Защита QR · по умолчанию",17);qrCaption.Size=new(210,36);
        var erpCaption=Theme.Label("Брать уровень из поля ERP",17);erpCaption.Size=new(210,36);
        var marginCaption=Theme.Label("Отступ QR, модулей",17);marginCaption.Size=new(210,36);
        qrPanel.Controls.AddRange([qrCaption,_qr,erpCaption,_qrField,marginCaption,_qrMargin]);
        qrPanel.SetFlowBreak(_qr,true);
        qrPanel.SetFlowBreak(_qrField,true);
        _qr.Items.AddRange(["L — около 7%","M — около 15%","Q — около 25%","H — около 30%"]);_qr.SelectedIndex=1;
        editing.Controls.Add(qrPanel,0,0);editing.Controls.Add(_rules,0,1);rules.Controls.Add(editing);assignments.Controls.Add(_templates);
        _rules.Columns.Add(new DataGridViewComboBoxColumn{Name="kind",HeaderText="Тип",DataSource=new[]{"Параметр","Текстовая область","QR","EAN-13","Code 128"},FillWeight=55});
        _rules.Columns.Add(new DataGridViewComboBoxColumn{Name="target",HeaderText="Параметр / область макета",DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton});
        _rules.Columns.Add(new DataGridViewComboBoxColumn{Name="source",HeaderText="Источник значения",DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton});
        _rules.EditingControlShowing+=(_,e)=>{if(e.Control is ComboBox combo){combo.DropDownStyle=ComboBoxStyle.DropDownList;combo.DropDownWidth=Math.Max(500,combo.Width);}};
        _templates.AllowUserToAddRows=false;_templates.AllowUserToDeleteRows=false;
        _templates.Columns.Add(new DataGridViewTextBoxColumn{Name="file",HeaderText="Макет MXL",ReadOnly=true,FillWeight=160});
        _templates.Columns.Add(new DataGridViewComboBoxColumn{Name="profile",HeaderText="Общий профиль данных"});
        _templates.Columns.Add(new DataGridViewTextBoxColumn{Name="blowMs",HeaderText="Поддув после датчика, мс",ValueType=typeof(string)});
        _templates.CellValidating+=(sender,e)=>{
            if(!_loading&&e.ColumnIndex==2&&e.RowIndex>=0&&!TryBlowDuration(e.FormattedValue,out _)){
                e.Cancel=true;_status.Text="Поддув: укажите 0–10 000 мс.";
            }
        };
        layout.Controls.Add(tabs,1,0);_status.Dock=DockStyle.Fill;layout.Controls.Add(_status,0,1);layout.SetColumnSpan(_status,2);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        var cancel=Theme.Button("ЗАКРЫТЬ");var apply=Theme.Button("ПРИМЕНИТЬ");var visual=Theme.Button("НА МАКЕТЕ");var custom=Theme.Button("СВОИ ПОЛЯ");
        foreach(var button in new[]{cancel,apply,visual,custom}){button.Width=200;footer.Controls.Add(button);}
        layout.Controls.Add(footer,0,2);layout.SetColumnSpan(footer,2);Controls.Add(layout);
        _templates.CurrentCellDirtyStateChanged+=(_,_)=>{if(_templates.IsCurrentCellDirty)_templates.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        _templates.CellValueChanged+=(_,e)=>{if(!_loading&&e.RowIndex>=0&&e.ColumnIndex==1)Run(()=>{
            string file=Convert.ToString(_templates.Rows[e.RowIndex].Cells[0].Value)??throw new InvalidDataException("Не выбран макет.");string name=Convert.ToString(_templates.Rows[e.RowIndex].Cells[1].Value)??"";
            if(name.Length>0)_catalog.Assign(file,name);else _catalog.Unassign(file);
        });};
        _templates.DataError+=(_,e)=>{e.ThrowException=false;_status.Text="Выберите существующий профиль.";};
        _rules.DataError+=(_,e)=>{e.ThrowException=false;_status.Text="Выберите значение из списка.";};
        _profiles.SelectedIndexChanged+=(_,_)=>SelectProfile();
        cancel.Click+=(_,_)=>Close();CancelButton=cancel;
        apply.Click+=(_,_)=>Run(ApplyChanges);
        visual.Click+=(_,_)=>Run(VisualEdit);
        custom.Click+=(_,_)=>Run(()=>{
            if(_editing is null)return;SaveRules();var profile=MxlDataProfile.Read(_catalog.Read(_editing));
            using var editor=new CustomFieldsForm(profile.ComputedFields);
            editor.ShowDialog(this);
            if(editor.Applied is not {} definitions)return;
            profile.ComputedFields=definitions;_catalog.Save(_editing,profile.Json());LoadRules();
        });
        RefreshNames();
        _loading=true;
        foreach(string file in templates.Concat(_catalog.Build().MxlTemplateProfiles.Keys).Concat(_catalog.Build().MxlTemplateBlowAfterSensorMs.Keys).Where(f=>Path.GetExtension(f).Equals(".mxl",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
            _templates.Rows.Add(file,_catalog.Assigned(file)??"",_catalog.BlowAfterSensorMs(file).ToString());
        _loading=false;
        _status.Text="";
    }
    private void ApplyChanges() {
        SaveRules();
        if(!_templates.EndEdit())throw new InvalidOperationException("Проверьте назначение профиля.");
        foreach(DataGridViewRow row in _templates.Rows) {
            if(!TryBlowDuration(row.Cells[2].Value,out int ms))throw new InvalidDataException("Поддув: укажите 0–10 000 мс.");
            _catalog.SetBlowAfterSensorMs(Convert.ToString(row.Cells[0].Value)??throw new InvalidDataException("Не выбран макет."),ms);
        }
        ValidateTemplates();
        Applied=_catalog.Build();
        _status.Text="";
    }
    private static bool TryBlowDuration(object? value,out int ms) {
        ms=0;
        string? text=Convert.ToString(value);
        return string.IsNullOrWhiteSpace(text)||int.TryParse(text,out ms)&&ms is >=0 and <=10000;
    }
    private static DataGridView Grid()=>new(){Dock=DockStyle.Fill,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(17),RowTemplate={Height=36},ColumnHeadersHeight=44,RowHeadersVisible=true};
    private void Run(Action action){try{action();}catch(Exception ex){_status.Text=ex.Message;}}
    private void RefreshNames(string? selected=null) {
        _loading=true;
        _profiles.Items.Clear();_profiles.Items.AddRange(_catalog.Names);
        var choices=(DataGridViewComboBoxColumn)_templates.Columns[1];choices.Items.Clear();choices.Items.Add("");choices.Items.AddRange(_catalog.Names);
        foreach(DataGridViewRow row in _templates.Rows)row.Cells[1].Value=_catalog.Assigned(Convert.ToString(row.Cells[0].Value)??throw new InvalidDataException("Не выбран макет."))??"";
        _profiles.SelectedItem=selected;_loading=false;
        if(_profiles.SelectedIndex<0&&_profiles.Items.Count>0)_profiles.SelectedIndex=0;else LoadRules();
    }
    private void SelectProfile() {
        if(_loading)return;
        try{SaveRules();LoadRules();}
        catch(Exception ex){_loading=true;_profiles.SelectedItem=_editing;_loading=false;_status.Text=ex.Message;}
    }
    private void LoadRules() {
        _editing=_profiles.SelectedItem as string;_rules.Rows.Clear();
        if(_editing is null){_rules.Enabled=false;return;}_rules.Enabled=true;
        var p=MxlDataProfile.Read(_catalog.Read(_editing));_name.Text=_editing;
        var names=new HashSet<string>(p.JobBindings.Keys.Where(n=>!n.StartsWith("__data_profile_",StringComparison.Ordinal)&&!n.StartsWith("__mxl_binding_",StringComparison.Ordinal)).Concat(p.NamedTextFields.Keys).Concat(p.Barcodes.Keys),StringComparer.Ordinal);
        foreach(string file in _catalog.Templates(_editing))try {
            byte[] bytes=ReadMxl(file);var physical=MxlFilePreview.ProfileFor(MxlDocument.Load(bytes));
            var model=new MxlBindingEditor(bytes,JsonSerializer.Serialize(p.Apply(physical)),shared:true);names.UnionWith(model.Targets.Select(t=>t.Name));
        }catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){_status.Text=ex.Message;}
        var targetColumn=(DataGridViewComboBoxColumn)_rules.Columns[1];targetColumn.Items.Clear();targetColumn.Items.AddRange(names.Order(StringComparer.Ordinal).Cast<object>().ToArray());
        var sources=ArticleFields.All.Select(f=>f.Name).Concat(new[]{"PRODUCT_CODE","PRODUCT_NAME","BatchNumber","BatchDate","BATCH","BATCH_DATE","BATCH_DATE_SHORT","UNIT_NUMBER","LENGTH_M","ROLL_COUNT","JOB_ID","JOB_SEQUENCE","УникКод",QrRules.VariablePartField,LogisticsRules.PayloadField,LogisticsRules.CaptionField,"QRErrorCorrection"})
            .Concat(p.ComputedFields.Keys).Concat(p.JobBindings.Values).Concat(p.NamedTextFields.Values.Select(v=>p.JobBindings.GetValueOrDefault(v,v))).Concat(p.Barcodes.Values.Select(v=>p.JobBindings.GetValueOrDefault(v.Field,v.Field))).Append(p.QrErrorCorrectionField).Where(n=>n.Length>0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var sourceColumn=(DataGridViewComboBoxColumn)_rules.Columns[2];sourceColumn.Items.Clear();sourceColumn.Items.AddRange(sources);
        _qrField.Items.Clear();_qrField.Items.Add("");_qrField.Items.AddRange(sources);
        _qr.SelectedIndex=p.QrErrorCorrection switch{"L"=>0,"Q"=>2,"H"=>3,_=>1};_qrField.Text=p.QrErrorCorrectionField;
        _qrMargin.Value=p.QrQuietZoneModules;
        foreach(var pair in p.JobBindings.Where(p=>!p.Key.StartsWith("__mxl_binding_",StringComparison.Ordinal)&&!p.Key.StartsWith("__data_profile_",StringComparison.Ordinal)))_rules.Rows.Add("Параметр",pair.Key,pair.Value);
        foreach(var pair in p.NamedTextFields)_rules.Rows.Add("Текстовая область",pair.Key,p.JobBindings.GetValueOrDefault(pair.Value,pair.Value));
        foreach(var pair in p.Barcodes)_rules.Rows.Add(pair.Value.Symbology switch{"Ean13"=>"EAN-13","Code128"=>"Code 128",_=>"QR"},pair.Key,p.JobBindings.GetValueOrDefault(pair.Value.Field,pair.Value.Field));
    }
    private void SaveRules() {
        if(_editing is null)return;
        if(!_rules.EndEdit())throw new InvalidDataException("Завершите редактирование привязки.");
        var old=MxlDataProfile.Read(_catalog.Read(_editing));
        var data=new MxlDataProfile{QrErrorCorrection=_qr.SelectedIndex switch{0=>"L",2=>"Q",3=>"H",_=>"M"},QrErrorCorrectionField=_qrField.Text.Trim(),QrQuietZoneModules=(int)_qrMargin.Value,ComputedFields=new(old.ComputedFields,StringComparer.Ordinal)};
        var used=new HashSet<string>(StringComparer.Ordinal);
        foreach(DataGridViewRow row in _rules.Rows) {
            if(row.IsNewRow)continue;
            string kind=Convert.ToString(row.Cells[0].Value)??"",target=(Convert.ToString(row.Cells[1].Value)??"").Trim(),source=(Convert.ToString(row.Cells[2].Value)??"").Trim();
            if(target.Length==0||source.Length==0)throw new InvalidDataException("В каждой строке укажите тип, параметр макета и поле данных.");
            bool barcode=kind is "QR" or "EAN-13" or "Code 128";
            if(!used.Add((barcode?"Код":kind)+":"+target))throw new InvalidDataException("Повторная привязка: "+target);
            if(kind=="Параметр")data.JobBindings.Add(target,source);
            else {
                string alias="__data_profile_"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind+":"+target)))[..20];data.JobBindings[alias]=source;
                if(kind=="Текстовая область")data.NamedTextFields.Add(target,alias);
                else if(barcode) {
                    var existing=old.Barcodes.GetValueOrDefault(target);
                    data.Barcodes.Add(target,new(){Field=alias,Symbology=kind switch{"EAN-13"=>"Ean13","Code 128"=>"Code128",_=>"Qr"},Rotation=existing?.Rotation??0,UseCellBounds=existing?.UseCellBounds??false});
                } else throw new InvalidDataException("Выберите тип привязки.");
            }
        }
        _catalog.Save(_editing,data.Json());
    }
    private void Create(bool copy){SaveRules();string name=_name.Text.Trim();_catalog.Create(name,copy?_editing:null);_editing=null;RefreshNames(name);}
    private void Rename() {
        if(_editing is null)return;SaveRules();string name=_name.Text.Trim();_catalog.Rename(_editing,name);_editing=null;
        RefreshNames(name);
    }
    private void Delete(){if(_editing is null)return;_catalog.Delete(_editing);_editing=null;RefreshNames();}
    private string Inside(string file) {
        string path=Path.GetFullPath(Path.Combine(_root,MxlDataProfiles.TemplateKey(file).Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(_root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Макет выходит за папку Templates.");return path;
    }
    private byte[] ReadMxl(string file) {
        string path=Inside(file);if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("MXL должен иметь размер до 5 МБ: "+file);
        return File.ReadAllBytes(path);
    }
    private void ValidateTemplates() {
        foreach(var pair in _catalog.Build().MxlTemplateProfiles) {
            var document=MxlDocument.Load(ReadMxl(pair.Key));var p=MxlDataProfile.Read(_catalog.Read(pair.Value));
            p.Apply(new(){Dpi=203,Language="WindowsDriver"},document).ValidateNames(document);
        }
    }
    private void VisualEdit() {
        if(_editing is null)return;SaveRules();
        string? selected=_templates.CurrentRow?.Cells[0].Value as string;
        string file=selected is not null&&_catalog.Assigned(selected)==_editing?selected:_catalog.Templates(_editing).FirstOrDefault()??throw new InvalidOperationException("Сначала назначьте профиль макету на вкладке «Макеты → профиль».");
        byte[] bytes=ReadMxl(file);var printing=MxlDataProfile.Read(_catalog.Read(_editing)).Apply(new(){Dpi=203,Language="WindowsDriver",AllowFontSubstitution=true});
        var options=_catalog.Build();
        bool Same(string other)=>Path.GetExtension(other).Equals(".mxl",StringComparison.OrdinalIgnoreCase)&&string.Equals(MxlDataProfiles.TemplateKey(other),MxlDataProfiles.TemplateKey(file),StringComparison.OrdinalIgnoreCase);
        var marker=options.Markers.FirstOrDefault(m=>Same(m.TemplateFile))?.Id??(options.ErpArticles.Templates.Values.Any(t=>Same(t.PalletMxl))?MarkerId.PalletSide1:MarkerId.Roll);
        using var visual=new MxlBindingsForm(bytes,JsonSerializer.Serialize(printing),_client,marker,file,shared:true,templateFile:file,options:options,templateRoot:_root);
        visual.ShowDialog(this);
        if(visual.Applied is not {} applied)return;
        if(!bytes.AsSpan().SequenceEqual(ReadMxl(file)))throw new InvalidOperationException("Макет изменён на диске. Откройте его повторно.");
        string? editing=_editing;if(applied.Catalog is {} result)_catalog=new(result);else _catalog.Save(_editing,MxlDataProfile.Read(applied.ProfileJson).Json());_editing=null;RefreshNames(editing);
    }
    internal void CheckLayoutSizes() {
        foreach(var size in new[]{new Size(1000,650),new Size(1280,820)}){ClientSize=size;PerformLayout();LayoutAudit.Check((Control)Controls[0]);}
    }
    internal void CheckEditing() {
        var profile=MxlDataProfile.Read(_catalog.Read(_editing!));
        profile.JobBindings["Номенклатура"]="PRODUCT_NAME";
        foreach(var code in MxlCodePreview.Describe(ReadMxl("test.mxl"),null))
            profile.Barcodes[code.Name]=new(){Symbology=code.Symbology,Field=code.Symbology=="Qr"?"УникКод":"EAN13"};
        _catalog.Save(_editing!,profile.Json());LoadRules();
        if(_rules.Columns[1] is not DataGridViewComboBoxColumn||_rules.Columns[2] is not DataGridViewComboBoxColumn)throw new InvalidOperationException("Profile target/source editors are not dropdowns.");
        _qr.SelectedIndex=3;_qrField.Text="QRErrorCorrection";_qrMargin.Value=1;SaveRules();
        string original=_editing??throw new InvalidOperationException("No selected shared profile.");
        int row=_templates.Rows.Add("test.mxl","");_templates.Rows[row].Cells[1].Value=original;
        _name.Text="Общий переименованный";Rename();
        ApplyChanges();
        if(Applied is not {} saved||DialogResult!=DialogResult.None||IsDisposed)
            throw new InvalidOperationException("Apply did not keep the profile editor open.");
        if(MxlDataProfiles.BlowAfterSensorMs(saved,"test.mxl")!=0)throw new InvalidOperationException("An empty blow duration did not use zero.");
        _templates.Rows[row].Cells[2].Value="250";
        ApplyChanges();
        if(Applied is null||MxlDataProfiles.BlowAfterSensorMs(Applied,"test.mxl")!=250)
            throw new InvalidOperationException("The template lost its blow duration.");
        var data=MxlDataProfile.Read(saved.MxlDataProfiles["Общий переименованный"]);
        if(saved.MxlTemplateProfiles["test.mxl"]!="Общий переименованный"||data.QrErrorCorrection!="H"||data.QrErrorCorrectionField!="QRErrorCorrection"||data.QrQuietZoneModules!=1||data.JobBindings["Номенклатура"]!="PRODUCT_NAME"||!data.Barcodes.ContainsKey("QRкод1"))
            throw new InvalidOperationException("Shared profile editor lost rules, QR protection or renamed assignments.");
    }
}
