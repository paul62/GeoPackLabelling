using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed partial class ArticleEditor : UserControl {
    private readonly Func<ManualArticleDraft,Task<UiReply>> _create = null!;
    private bool _busy;
    private readonly DataGridViewComboBoxCell[] _layoutChoices=Enumerable.Range(0,4).Select(_=>new DataGridViewComboBoxCell()).ToArray();
    private readonly ArticleTemplateSelection _savedTemplates=new();
    public event Action? Closed;
    public event Action? Saved;
    public ArticleEditor() => InitializeComponent();

    internal ArticleEditor(Func<ManualArticleDraft,Task<UiReply>> create,ArticleEditView? article=null,bool copy=false,ArticleTemplateChoices? templates=null,Action<ArticleEditView>? preview=null) : this() {
        _create=create;
        _savedTemplates=article?.Templates??new();
        foreach(var field in ArticleFields.All) {
            int row=_fields.Rows.Add(field.Caption+(field.Required?" *":""));
            _fields.Rows[row].Cells[1].Value=article is null?(field.Type=="bool"?"0":""):copy&&field.Name=="ProductEKN"?null:article.Fields.GetValueOrDefault(field.Name);
            _fields.Rows[row].Tag=field.Name;
            if(field.Type=="ean")
                if(_fields.Rows[row].Cells[1] is DataGridViewTextBoxCell barcode)barcode.MaxInputLength=13;
            if(field.Name=="LabelTemplate") {
                _fields.Rows[row].Cells[1].ReadOnly=true;
                var saved=_savedTemplates;
                AddTemplate("Локальный макет рулона",_layoutChoices[0],templates?.Roll??[],saved.RollMxl);
                AddTemplate("Локальный макет поддона",_layoutChoices[1],templates?.Pallet??[],saved.PalletMxl);
                AddTemplate("Макет рулона при пустом поле 1С",_layoutChoices[2],templates?.Roll??[],saved.AutoRollMxl);
                AddTemplate("Макет поддона при пустом поле 1С",_layoutChoices[3],templates?.Pallet??[],saved.AutoPalletMxl);
            } else if(field.Name=="PalletLabelTemplate") {
                _fields.Rows[row].Cells[1].ReadOnly=true;
            } else if(field.Name=="QREnabled") {
                string value=Convert.ToString(_fields.Rows[row].Cells[1].Value)=="1"?"1":"0";
                _fields.Rows[row].Cells[1]=new DataGridViewCheckBoxCell{TrueValue="1",FalseValue="0",Value=value};
            } else if(field.Name=="QRErrorCorrection") {
                var level=new DataGridViewComboBoxCell();
                level.Items.AddRange("", "L", "M", "Q", "H");
                string value=Convert.ToString(_fields.Rows[row].Cells[1].Value)??"";
                level.Value=level.Items.Contains(value)?value:"";
                _fields.Rows[row].Cells[1]=level;
            }
            _fields.Rows[row].Cells[1].ToolTipText=field.Type=="date"?"ГГГГ-ММ-ДД":field.Length>0?$"Не больше {field.Length} символов":field.Type is "int" or "bool"?"Целое неотрицательное число":"";
        }
        _preview.Visible=article is not null&&!copy&&preview is not null;
        _preview.Click+=(_,_)=>{if(article is not null&&!_busy)preview?.Invoke(article);};
        if(copy)_title.Text="КОПИЯ АРТИКУЛА";
        else if(article is not null)_title.Text="РЕДАКТИРОВАНИЕ АРТИКУЛА";
        _save.Click+=async(_,_)=>await SaveAsync();_cancel.Click+=(_,_)=>{if(!_busy)Closed?.Invoke();};
    }
    private void AddTemplate(string caption,DataGridViewComboBoxCell cell,string[] choices,string? value) {
        int row=_fields.Rows.Add(caption);
        cell.Items.Add("");
        cell.Items.AddRange(choices);
        if(!string.IsNullOrEmpty(value)&&!cell.Items.Contains(value))cell.Items.Add(value);
        cell.Value=value??"";
        cell.DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton;
        _fields.Rows[row].Cells[1]=cell;
    }
    private async Task SaveAsync() {
        if(_busy)return;_fields.EndEdit();
        var fields=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(DataGridViewRow row in _fields.Rows)if(row.Tag is string name)fields[name]=Convert.ToString(row.Cells[1].Value);
        _busy=true;_save.Enabled=_cancel.Enabled=_fields.Enabled=false;
        try {
            string? Value(int i)=>Convert.ToString(_layoutChoices[i].Value);
            var reply=await _create(new(fields,new(Value(0),Value(1),
                KeepLegacy(Value(0),_savedTemplates.RollMxl,_savedTemplates.RollProfile),
                KeepLegacy(Value(1),_savedTemplates.PalletMxl,_savedTemplates.PalletProfile),
                Value(2),Value(3),
                KeepLegacy(Value(2),_savedTemplates.AutoRollMxl,_savedTemplates.AutoRollProfile),
                KeepLegacy(Value(3),_savedTemplates.AutoPalletMxl,_savedTemplates.AutoPalletProfile))));
            if(IsDisposed)return;
            if(reply.Accepted){Saved?.Invoke();Closed?.Invoke();}else _message.Text=reply.Message;
        } catch(Exception ex){if(!IsDisposed)_message.Text="Сохранение не подтверждено. Обновите список перед повтором. "+ex.Message;}
        finally{if(!IsDisposed){_busy=false;_save.Enabled=_cancel.Enabled=_fields.Enabled=true;}}
    }
    private static string? KeepLegacy(string? current,string? previous,string? profile) =>
        string.Equals(current??"",previous??"",StringComparison.OrdinalIgnoreCase)?profile:null;
    internal async Task CheckEditingAsync(string code) {
        PerformLayout();LayoutAudit.Check(this);
        var product=_fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductEKN");
        if(product.Cells[1].ReadOnly||Convert.ToString(product.Cells[1].Value)!=code||_save.Size!=_cancel.Size)throw new InvalidOperationException("Edit mode did not expose EKN or keep equal action sizes.");
        _fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductCategory").Cells[1].Value="ПРАВКА АДМИНИСТРАТОРА";
        await SaveAsync();
    }
}
