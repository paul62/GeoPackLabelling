using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class MxlBindingsForm:Form {
    private sealed record FieldChoice(string Name,string Caption) {
        public string Display=>Name.Length==0?"— не назначено —":Name+" — "+Caption;
        public override string ToString()=>Display;
    }
    private readonly MxlBindingEditor _model;
    private readonly EquipmentClient _client;
    private readonly MarkerId _marker;
    private readonly MxlBindingCanvas _canvas=new(){Dock=DockStyle.Fill};
    private readonly DataGridView _table=new(){Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,Font=Theme.Font(16),RowTemplate={Height=38},ColumnHeadersHeight=44};
    private bool _refreshing;
    private readonly FlowLayoutPanel _tools=new(){Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(8)};
    private readonly ComboBox _targets=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)},
        _source=new(){DropDownStyle=ComboBoxStyle.DropDown,Font=Theme.Font(17),MaxLength=128},
        _type=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)};
    private readonly Button _bind=Theme.Button("НАЗНАЧИТЬ ПОЛЕ"),_remove=Theme.Button("УБРАТЬ ПРИВЯЗКУ"),
        _article=Theme.Button("ДАННЫЕ АРТИКУЛА"),_original=Theme.Button("ИСХОДНЫЙ МАКЕТ"),
        _apply=Theme.Button("ПРИМЕНИТЬ"),_cancel=Theme.Button("ОТМЕНА");
    private readonly Label _status=Theme.Label("",16),_typeLabel=Theme.Label("Тип штрихкода",17);
    private readonly TextBox _value=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(16)};
    private readonly CheckBox _showBound=new(){Text="Показать привязанные",Font=Theme.Font(17),Checked=true};
    private readonly Button _custom=Theme.Button("СВОИ ПОДСТАНОВКИ");
    private readonly bool _preview;
    private readonly string? _templateFile;
    private ArticlePreviewData? _data;
    private readonly ComboBox _qrLevel=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)},_qrSource=new(){DropDownStyle=ComboBoxStyle.DropDown,Font=Theme.Font(17),MaxLength=128};
    private readonly NumericUpDown _qrMargin=new(){Minimum=0,Maximum=16,Value=4,Font=Theme.Font(17)};
    private readonly CancellationTokenSource _stop=new();
    private bool _rendering;
    internal string ProfileJson=>_model.ProfileJson;
    internal ArticlePreviewData? PreviewData=>_data is null?null:_model.ApplyTo(_data);
    internal MxlBindingsForm(byte[] mxl,string? profileJson,EquipmentClient client,MarkerId marker,string caption,bool shared=false,ArticlePreviewData? data=null,bool preview=false,string? templateFile=null) {
        _model=new(mxl,profileJson,shared);_client=client;_marker=marker;_preview=preview;_data=data;_templateFile=templateFile;
        Text="Подстановка параметров · "+caption;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        ClientSize=new(1200,800);MinimumSize=new(900,620);StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Padding=new(8)};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));layout.ColumnStyles.Add(new(SizeType.Absolute,360));
        layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,230));layout.RowStyles.Add(new(SizeType.Absolute,64));
        layout.Controls.Add(_canvas,0,0);layout.Controls.Add(_tools,1,0);layout.SetRowSpan(_tools,2);layout.Controls.Add(_table,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        _cancel.Width=160;_apply.Width=200;footer.Controls.AddRange([_cancel,_apply]);layout.Controls.Add(footer,0,2);layout.SetColumnSpan(footer,2);Controls.Add(layout);
        void Add(Control control,int height){control.Size=new(320,height);control.Margin=new(0,0,0,8);_tools.Controls.Add(control);}
        Add(Theme.Label("Выберите область на макете или строку таблицы. В столбце «Подстановка» выберите поле ERP либо пользовательское поле.",17),90);
        Add(_showBound,32);Add(_custom,48);
        Add(Theme.Label("Значение выбранного поля",17),28);Add(_value,80);
        Add(_typeLabel,28);Add(_type,36);Add(_bind,48);Add(_remove,48);Add(_article,48);Add(_original,48);
        Add(Theme.Label("Защита QR от повреждений · по умолчанию",17),44);Add(_qrLevel,36);
        Add(Theme.Label("Поле ERP для защиты QR (пусто — постоянный уровень)",17),56);Add(_qrSource,36);
        _qrLevel.Items.AddRange(["L — около 7%","M — около 15%","Q — около 25%","H — около 30%"]);
        _qrLevel.SelectedIndex=_model.QrErrorCorrection switch{"L"=>0,"Q"=>2,"H"=>3,_=>1};
        _qrSource.Items.AddRange(["","QRErrorCorrection"]);_qrSource.Text=_model.QrErrorCorrectionField;
        Add(Theme.Label("Отступ QR, модулей",17),28);Add(_qrMargin,36);_qrMargin.Value=_model.QrQuietZoneModules;
        _qrMargin.ValueChanged+=async(_,_)=>await RefreshQrAsync();
        _qrLevel.SelectedIndexChanged+=async(_,_)=>await RefreshQrAsync();
        _qrSource.TextChanged+=async(_,_)=>await RefreshQrAsync();
        Add(Theme.Label("Колесо — масштаб; правая кнопка — перемещение; двойной щелчок — весь макет. MXL не изменяется. "+
            (preview?"«Применить» обновляет основной просмотр. Привязки действуют до открытия другого макета; производственные настройки не меняются.":"«Применить» переносит профиль в настройки; затем нажмите «Сохранить»."),16),148);
        Add(_status,180);
        _type.Items.AddRange(["QR","EAN-13","Code 128"]);_type.SelectedIndex=0;
        foreach(var field in ArticleFields.All)_source.Items.Add(new FieldChoice(field.Name,field.Caption));
        foreach(var pair in new (string,string)[]{("PRODUCT_CODE","Код продукта"),("PRODUCT_NAME","Название продукта"),("BATCH","Партия"),
            ("BATCH_DATE","Дата партии"),("BATCH_DATE_SHORT","Дата партии без века"),("UNIT_NUMBER","Номер изделия"),
            ("LENGTH_M","Длина рулона"),("ROLL_COUNT","Число рулонов"),("JOB_ID","Идентификатор задания"),("JOB_SEQUENCE","Номер задания"),
            ("УникКод","Готовый QR"),(QrRules.VariablePartField,"Изменяемая часть QR (код времени + случайная часть)"),(LogisticsRules.PayloadField,"Логистический код"),(LogisticsRules.CaptionField,"Подпись логистического кода")})
            _source.Items.Add(new FieldChoice(pair.Item1,pair.Item2));
        AddArticleFields();
        _table.Columns.Add(new DataGridViewTextBoxColumn{Name="target",HeaderText="Параметр / область макета",ReadOnly=true,FillWeight=110});
        _table.Columns.Add(new DataGridViewComboBoxColumn{Name="source",HeaderText="Доступная подстановка",ValueMember="Name",DisplayMember="Display",FillWeight=130,DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton});
        _table.Columns.Add(new DataGridViewTextBoxColumn{Name="value",HeaderText="Значение",ReadOnly=true,FillWeight=100});
        // SelectionChanged can still expose the previous CurrentRow in WinForms.
        _table.CurrentCellChanged+=(_,_)=>{if(!_refreshing&&_table.CurrentRow?.Tag is MxlBindingTarget target)_targets.SelectedItem=target;};
        _table.CurrentCellDirtyStateChanged+=(_,_)=>{if(_table.IsCurrentCellDirty)_table.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        _table.CellValueChanged+=(_,e)=>{
            if(_refreshing||e.RowIndex<0||e.ColumnIndex!=1||!IsHandleCreated)return;
            var row=_table.Rows[e.RowIndex];var target=(MxlBindingTarget)row.Tag!;string source=Convert.ToString(row.Cells[1].Value)??"";
            string symbology=Selected==target?_type.SelectedIndex switch{1=>"Ean13",2=>"Code128",_=>"Qr"}:_model.Symbology(target);
            BeginInvoke(async()=>{
                if(IsDisposed||_rendering)return;
                try{if(source.Length==0)_model.Remove(target);else _model.Bind(target,source,symbology);RefreshTargets();await RenderAsync();}
                catch(Exception ex){_status.Text=ex.Message;}
            });
        };
        _table.DataError+=(_,e)=>{e.ThrowException=false;_status.Text="Выберите доступную подстановку из списка.";};
        _source.SelectedIndexChanged+=(_,_)=>ShowValue();_source.TextChanged+=(_,_)=>ShowValue();
        _canvas.Targets=_model.Targets;
        _targets.SelectedIndexChanged+=(_,_)=>SelectTarget();
        _showBound.CheckedChanged+=(_,_)=>RefreshTargets();
        _canvas.TargetSelected+=target=>{
            if(_model.IsBound(target))_showBound.Checked=true;
            _targets.SelectedItem=_targets.Items.Cast<MxlBindingTarget>().FirstOrDefault(t=>t.Kind==target.Kind&&t.Name==target.Name);
            _canvas.Selected=target;_canvas.Invalidate();
        };
        _bind.Click+=async(_,_)=>await ChangeBindingAsync(false);_remove.Click+=async(_,_)=>await ChangeBindingAsync(true);
        _article.Click+=async(_,_)=>await ChooseArticleAsync();_original.Click+=async(_,_)=>{_data=null;RefreshTargets();await RenderAsync();};
        _custom.Click+=async(_,_)=>{
            using var editor=new CustomFieldsForm(_model.ComputedFields,_data?.Fields);
            if(editor.ShowDialog(this)!=DialogResult.OK)return;
            try{_model.ConfigureComputedFields(editor.Result);AddArticleFields();RefreshTargets();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
        };
        _cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=_cancel;
        _apply.Click+=(_,_)=>{
            try {CommitTable();ConfigureQr();if(!_preview)_model.ValidateForPrinting();DialogResult=DialogResult.OK;Close();}
            catch(Exception ex){_status.Text="Профиль не готов к печати: "+ex.Message;}
        };
        RefreshTargets();
        Shown+=async(_,_)=>await RenderAsync();
    }
    private MxlBindingTarget? Selected=>_targets.SelectedItem as MxlBindingTarget;
    private void RefreshTargets() {
        _refreshing=true;
        try {
        var selected=Selected;_targets.Items.Clear();
        _targets.Items.AddRange(_model.Targets.DistinctBy(t=>(t.Kind,t.Name)).Where(t=>_showBound.Checked||!_model.IsBound(t)).Cast<object>().ToArray());
        _bind.Enabled=_remove.Enabled=_targets.Items.Count>0;
        _targets.SelectedItem=selected is null?null:_targets.Items.Cast<MxlBindingTarget>().FirstOrDefault(t=>t.Kind==selected.Kind&&t.Name==selected.Name);
        if(_targets.SelectedIndex<0&&_targets.Items.Count>0)_targets.SelectedIndex=0;
        if(_targets.Items.Count==0) {
            _canvas.Selected=null;_canvas.Invalidate();_source.SelectedIndex=-1;_value.Clear();
            _status.Text=_model.Targets.Count==0?"В макете нет параметров или именованных областей. Создайте их в 1С и откройте макет повторно.":"Все поля привязаны. Включите «Показать привязанные», чтобы изменить или удалить назначение.";
        }
        RebuildTable();
        } finally{_refreshing=false;}
        SelectTarget();
    }
    private void RebuildTable() {
        if(_table.Columns.Count==0)return;
        var selected=Selected;_table.Rows.Clear();
        var names=_source.Items.Cast<FieldChoice>().Select(f=>f.Name).Concat(_model.Targets.Where(_model.IsBound).Select(_model.Source)).Where(n=>n.Length>0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var choices=new[]{new FieldChoice("","")}.Concat(names.Select(n=>_source.Items.Cast<FieldChoice>().FirstOrDefault(f=>f.Name==n)??new FieldChoice(n,"Поле профиля"))).ToArray();
        ((DataGridViewComboBoxColumn)_table.Columns[1]).DataSource=choices;
        IReadOnlyDictionary<string,string> fields=_data is null?new Dictionary<string,string>():SubstitutionFields.Evaluate(_model.ComputedFields,_data.Fields,preview:true).Fields;
        foreach(MxlBindingTarget target in _targets.Items) {
            string source=_model.IsBound(target)?_model.Source(target):"";
            int index=_table.Rows.Add(target.ToString(),source,fields.GetValueOrDefault(source,"—"));_table.Rows[index].Tag=target;
            if(target==selected)_table.CurrentCell=_table.Rows[index].Cells[0];
        }
    }
    private void CommitTable() {
        _table.EndEdit();
        foreach(DataGridViewRow row in _table.Rows) {
            var target=(MxlBindingTarget)row.Tag!;string source=Convert.ToString(row.Cells[1].Value)??"";
            if(source.Length==0){if(_model.IsBound(target))_model.Remove(target);}
            else if(!_model.IsBound(target)||_model.Source(target)!=source)_model.Bind(target,source,_model.Symbology(target));
        }
    }
    private void SelectTarget() {
        if(_refreshing)return;
        if(Selected is not {} target)return;
        _canvas.Selected=target;_canvas.Invalidate();
        string source=_model.Source(target);_source.SelectedIndex=-1;
        var choice=_source.Items.Cast<FieldChoice>().FirstOrDefault(f=>f.Name==source);
        if(choice is not null)_source.SelectedItem=choice;else _source.Text=source;
        _type.Enabled=_typeLabel.Enabled=target.Kind==MxlBindingKind.Barcode;
        _type.SelectedIndex=_model.Symbology(target) switch{"Ean13"=>1,"Code128"=>2,_=>0};
        _status.Text=target+"\r\nИсточник: "+(source.Length==0?"не назначен":source)+
            (target.Kind==MxlBindingKind.Parameter?"\r\nПривязка применяется ко всем вхождениям этого параметра.":"");
        ShowValue();
        if(_table.CurrentRow?.Tag is not MxlBindingTarget current||current!=target) {
            foreach(DataGridViewRow row in _table.Rows)if(row.Tag is MxlBindingTarget item&&item==target){_table.CurrentCell=row.Cells[0];break;}
        }
    }
    private void ShowValue() {
        string name=_source.SelectedItem is FieldChoice field?field.Name:_source.Text.Trim();
        if(_data is null){_value.Text="Выберите данные артикула для подстановки.";return;}
        try {
            var values=SubstitutionFields.Evaluate(_model.ComputedFields,_data.Fields,preview:true).Fields;
            _value.Text=values.TryGetValue(name,out var value)?(string.IsNullOrEmpty(value)?"(пустое значение)":value):"Поле отсутствует в выбранных данных.";
        }catch(Exception ex){_value.Text=ex.Message;}
    }
    private void AddArticleFields() {
        foreach(var field in _source.Items.Cast<FieldChoice>().Where(f=>f.Caption=="Пользовательское поле").ToArray())_source.Items.Remove(field);
        foreach(string name in _model.ComputedFields.Keys)_source.Items.Add(new FieldChoice(name,"Пользовательское поле"));
        if(_data is null)return;
        foreach(string name in _data.Fields.Keys.Order(StringComparer.Ordinal))
            if(!_source.Items.Cast<FieldChoice>().Any(f=>f.Name==name))_source.Items.Add(new FieldChoice(name,"Поле выбранного артикула"));
    }
    private async Task ChangeBindingAsync(bool remove) {
        if(_rendering||Selected is not {} target)return;
        try {
            ConfigureQr();
            if(remove)_model.Remove(target);
            else _model.Bind(target,_source.SelectedItem is FieldChoice field?field.Name:_source.Text,_type.SelectedIndex switch{1=>"Ean13",2=>"Code128",_=>"Qr"});
            RefreshTargets();await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task ChooseArticleAsync() {
        if(_rendering)return;
        try {
            using var picker=new ArticlePreviewPicker(_client,_data?.Marker??_marker,_templateFile);
            if(picker.ShowDialog(this)!=DialogResult.OK||picker.Selected is null)return;
            _data=picker.Selected;
            ConfigureQr();
            AddArticleFields();RefreshTargets();ShowValue();
            await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private void ConfigureQr()=>_model.ConfigureQr(_qrLevel.SelectedIndex switch{0=>"L",2=>"Q",3=>"H",_=>"M"},_qrSource.Text,(int)_qrMargin.Value);
    private async Task RefreshQrAsync() {
        if(_rendering)return;
        try{ConfigureQr();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task RenderAsync() {
        if(_rendering||IsDisposed)return;
        _rendering=true;_tools.Enabled=_apply.Enabled=_table.Enabled=false;
        _canvas.ClearImage();
        var ct=_stop.Token;var data=_data;
        try {
            var result=await Task.Run(()=>_model.Render(data,ct),ct);if(IsDisposed)return;
            _canvas.ShowImage(result.Png);
            if(data is not null)_status.Text="Просмотр артикула "+data.Product.Code+".\r\n"+string.Join("\r\n",result.Warnings);
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) {
        } catch(Exception ex) {
            // A bad binding must not leave a previously filled label visible as its result.
            if(!IsDisposed) {
                try {
                    var original=await Task.Run(()=>_model.Render(ct:ct),ct);
                    if(!IsDisposed)_canvas.ShowImage(original.Png);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
                  catch(Exception sourceError){if(!IsDisposed)_status.Text="Исходный макет недоступен: "+sourceError.Message;}
                if(!IsDisposed)_status.Text="Подстановка не выполнена: "+ex.Message;
            }
        } finally {
            _rendering=false;if(!IsDisposed)_tools.Enabled=_apply.Enabled=_table.Enabled=true;
        }
    }
    internal async Task CheckEditorAsync() {
        await RenderAsync();
        foreach(var size in new[]{new Size(900,620),new Size(1200,800),new Size(1600,900)}) {
            ClientSize=size;PerformLayout();
            var layout=(TableLayoutPanel)Controls[0];layout.PerformLayout();LayoutAudit.Check(layout);
            _tools.PerformLayout();
            foreach(Control control in _tools.Controls)if(control.Right>_tools.ClientSize.Width||control.Width<1)throw new InvalidOperationException("Binding editor sidebar is clipped.");
            _canvas.CheckTargetSelection();
        }
        var target=_model.Targets.First(t=>t.Kind==MxlBindingKind.Parameter);
        _showBound.Checked=true;
        _targets.SelectedItem=target;_source.SelectedIndex=-1;_source.Text="PRODUCT_NAME";
        await ChangeBindingAsync(false);
        if(_model.Source(target)!="PRODUCT_NAME")throw new InvalidOperationException("Visual selection did not update its profile binding.");
        _showBound.Checked=false;
        if(_targets.Items.Cast<MxlBindingTarget>().Any(t=>t.Kind==target.Kind&&t.Name==target.Name))throw new InvalidOperationException("Bound parameter remained in the unbound list.");
        _showBound.Checked=true;_targets.SelectedItem=target;
        if(_data is not null) {
            if(_value.Text!=_data.Fields.GetValueOrDefault("PRODUCT_NAME")||PreviewData?.Product!=_data.Product)
                throw new InvalidOperationException("Binding editor lost the selected article or source value.");
            if(!_canvas.HasImage)throw new InvalidOperationException("Binding editor failed to update its filled preview.");
            using(var custom=new CustomFieldsForm(_model.ComputedFields,_data.Fields))custom.CheckEditing();
            _model.ConfigureComputedFields(new Dictionary<string,string>{{"ОписаниеДляПревью","{ProductCategory}, линия 12"}});
            AddArticleFields();RefreshTargets();
            var row=_table.Rows.Cast<DataGridViewRow>().Single(r=>r.Tag is MxlBindingTarget t&&t==target);
            row.Cells[1].Value="ОписаниеДляПревью";CommitTable();await RenderAsync();
            if(_model.Source(target)!="ОписаниеДляПревью"||!_table.Columns[0].ReadOnly||_tools.Controls.Contains(_targets))
                throw new InvalidOperationException("Binding table did not persist a computed source or still shows a parameter dropdown.");
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing&&!IsDisposed){_stop.Cancel();_stop.Dispose();_targets.Dispose();_source.Dispose();}
        base.Dispose(disposing);
    }
}
