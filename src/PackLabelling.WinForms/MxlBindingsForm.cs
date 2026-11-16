using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed class MxlBindingsForm:Form {
    private sealed record FieldChoice(string Name,string Caption) {
        public override string ToString()=>Name+" — "+Caption;
    }
    private readonly MxlBindingEditor _model;
    private readonly EquipmentClient _client;
    private readonly MarkerId _marker;
    private readonly MxlBindingCanvas _canvas=new(){Dock=DockStyle.Fill};
    private readonly FlowLayoutPanel _tools=new(){Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(8)};
    private readonly ComboBox _targets=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)},
        _source=new(){DropDownStyle=ComboBoxStyle.DropDown,Font=Theme.Font(17),MaxLength=128},
        _type=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)};
    private readonly Button _bind=Theme.Button("НАЗНАЧИТЬ ПОЛЕ"),_remove=Theme.Button("УБРАТЬ ПРИВЯЗКУ"),
        _article=Theme.Button("ДАННЫЕ АРТИКУЛА"),_original=Theme.Button("ИСХОДНЫЙ МАКЕТ"),
        _apply=Theme.Button("ПРИМЕНИТЬ"),_cancel=Theme.Button("ОТМЕНА");
    private readonly Label _status=Theme.Label("",16),_typeLabel=Theme.Label("Тип штрихкода",17);
    private readonly TextBox _value=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(16)};
    private readonly bool _preview;
    private readonly string? _templateFile;
    private ArticlePreviewData? _data;
    private readonly ComboBox _qrLevel=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(17)},_qrSource=new(){DropDownStyle=ComboBoxStyle.DropDown,Font=Theme.Font(17),MaxLength=128};
    private readonly CancellationTokenSource _stop=new();
    private bool _rendering;
    internal string ProfileJson=>_model.ProfileJson;
    internal ArticlePreviewData? PreviewData=>_data is null?null:_model.ApplyTo(_data);
    internal MxlBindingsForm(byte[] mxl,string? profileJson,EquipmentClient client,MarkerId marker,string caption,bool shared=false,ArticlePreviewData? data=null,bool preview=false,string? templateFile=null) {
        _model=new(mxl,profileJson,shared);_client=client;_marker=marker;_preview=preview;_data=data;_templateFile=templateFile;
        Text="Подстановка параметров · "+caption;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        ClientSize=new(1200,800);MinimumSize=new(900,620);StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,Padding=new(8)};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));layout.ColumnStyles.Add(new(SizeType.Absolute,360));
        layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,64));
        layout.Controls.Add(_canvas,0,0);layout.Controls.Add(_tools,1,0);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        _cancel.Width=160;_apply.Width=200;footer.Controls.AddRange([_cancel,_apply]);layout.Controls.Add(footer,0,1);layout.SetColumnSpan(footer,2);Controls.Add(layout);
        void Add(Control control,int height){control.Size=new(320,height);control.Margin=new(0,0,0,8);_tools.Controls.Add(control);}
        Add(Theme.Label("Выберите зелёную область на макете или элемент из списка. Повторный щелчок переключает перекрывающиеся области.",17),90);
        Add(_targets,36);Add(Theme.Label("Поле задания / ERP (можно ввести имя)",17),44);Add(_source,36);
        Add(Theme.Label("Значение выбранного поля",17),28);Add(_value,80);
        Add(_typeLabel,28);Add(_type,36);Add(_bind,48);Add(_remove,48);Add(_article,48);Add(_original,48);
        Add(Theme.Label("Защита QR от повреждений · по умолчанию",17),44);Add(_qrLevel,36);
        Add(Theme.Label("Поле ERP для защиты QR (пусто — постоянный уровень)",17),56);Add(_qrSource,36);
        _qrLevel.Items.AddRange(["L — около 7%","M — около 15%","Q — около 25%","H — около 30%"]);
        _qrLevel.SelectedIndex=_model.QrErrorCorrection switch{"L"=>0,"Q"=>2,"H"=>3,_=>1};
        _qrSource.Items.AddRange(["","QRErrorCorrection"]);_qrSource.Text=_model.QrErrorCorrectionField;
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
        _source.SelectedIndexChanged+=(_,_)=>ShowValue();_source.TextChanged+=(_,_)=>ShowValue();
        _canvas.Targets=_model.Targets;_targets.Items.AddRange(_model.Targets.Cast<object>().ToArray());
        _targets.SelectedIndexChanged+=(_,_)=>SelectTarget();
        _canvas.TargetSelected+=target=>_targets.SelectedItem=target;
        _bind.Click+=async(_,_)=>await ChangeBindingAsync(false);_remove.Click+=async(_,_)=>await ChangeBindingAsync(true);
        _article.Click+=async(_,_)=>await ChooseArticleAsync();_original.Click+=async(_,_)=>{_data=null;await RenderAsync();};
        _cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=_cancel;
        _apply.Click+=(_,_)=>{
            try {ConfigureQr();if(!_preview)_model.ValidateForPrinting();DialogResult=DialogResult.OK;Close();}
            catch(Exception ex){_status.Text="Профиль не готов к печати: "+ex.Message;}
        };
        if(_targets.Items.Count>0)_targets.SelectedIndex=0;
        else {_bind.Enabled=_remove.Enabled=false;_status.Text="В макете нет параметров или именованных областей. Создайте их в 1С и откройте макет повторно.";}
        Shown+=async(_,_)=>await RenderAsync();
    }
    private MxlBindingTarget? Selected=>_targets.SelectedItem as MxlBindingTarget;
    private void SelectTarget() {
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
    }
    private void ShowValue() {
        string name=_source.SelectedItem is FieldChoice field?field.Name:_source.Text.Trim();
        _value.Text=_data is null?"Выберите данные артикула для подстановки.":
            _data.Fields.TryGetValue(name,out var value)?(string.IsNullOrEmpty(value)?"(пустое значение)":value):"Поле отсутствует в выбранных данных.";
    }
    private void AddArticleFields() {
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
            SelectTarget();await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task ChooseArticleAsync() {
        if(_rendering)return;
        try {
            using var picker=new ArticlePreviewPicker(_client,_data?.Marker??_marker,_templateFile);
            if(picker.ShowDialog(this)!=DialogResult.OK||picker.Selected is null)return;
            _data=picker.Selected;
            ConfigureQr();
            AddArticleFields();ShowValue();
            await RenderAsync();
        } catch(Exception ex){_status.Text=ex.Message;}
    }
    private void ConfigureQr()=>_model.ConfigureQr(_qrLevel.SelectedIndex switch{0=>"L",2=>"Q",3=>"H",_=>"M"},_qrSource.Text);
    private async Task RefreshQrAsync() {
        if(_rendering)return;
        try{ConfigureQr();await RenderAsync();}catch(Exception ex){_status.Text=ex.Message;}
    }
    private async Task RenderAsync() {
        if(_rendering||IsDisposed)return;
        _rendering=true;_tools.Enabled=_apply.Enabled=false;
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
            _rendering=false;if(!IsDisposed)_tools.Enabled=_apply.Enabled=true;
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
        _targets.SelectedItem=target;_source.SelectedIndex=-1;_source.Text="PRODUCT_NAME";
        await ChangeBindingAsync(false);
        if(_model.Source(target)!="PRODUCT_NAME")throw new InvalidOperationException("Visual selection did not update its profile binding.");
        if(_data is not null) {
            if(_value.Text!=_data.Fields.GetValueOrDefault("PRODUCT_NAME")||PreviewData?.Product!=_data.Product)
                throw new InvalidOperationException("Binding editor lost the selected article or source value.");
            if(!_canvas.HasImage)throw new InvalidOperationException("Binding editor failed to update its filled preview.");
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing&&!IsDisposed){_stop.Cancel();_stop.Dispose();}
        base.Dispose(disposing);
    }
}
