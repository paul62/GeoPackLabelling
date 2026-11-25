using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ArticleEditor : UserControl {
    private readonly DataGridView _fields=new();
    private readonly Label _title=Theme.Label("НОВЫЙ АРТИКУЛ",24),_message=Theme.Label("",18);
    private readonly Button _save=Theme.Button("СОХРАНИТЬ"),_cancel=Theme.Button("ОТМЕНА");
    private readonly Func<ManualArticleDraft,Task<UiReply>> _create;
    private bool _busy;
    private readonly DataGridViewComboBoxCell[] _layoutChoices=Enumerable.Range(0,8).Select(_=>new DataGridViewComboBoxCell()).ToArray();
    public event Action? Closed;
    public event Action? Saved;
    public ArticleEditor(Func<ManualArticleDraft,Task<UiReply>> create,ArticleEditView? article=null,bool copy=false,ArticleTemplateChoices? templates=null) {
        _create=create;BackColor=Theme.Canvas;AutoScaleMode=AutoScaleMode.None;Name="ManualArticleEditor";
        _fields.AllowUserToAddRows=_fields.AllowUserToDeleteRows=false;_fields.RowHeadersVisible=false;
        _fields.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_fields.Font=Theme.Font(18);_fields.RowTemplate.Height=48;_fields.ColumnHeadersHeight=48;
        _fields.BackgroundColor=Theme.Widget;_fields.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _fields.Columns.Add(new DataGridViewTextBoxColumn{Name="field",HeaderText="ПОЛЕ",ReadOnly=true,FillWeight=45});
        _fields.Columns.Add(new DataGridViewTextBoxColumn{Name="value",HeaderText="ЗНАЧЕНИЕ",FillWeight=55,MaxInputLength=250});
        foreach(var field in ArticleFields.All) {
            int row=_fields.Rows.Add(field.Caption+(field.Required?" *":""),article is null?(field.Type=="bool"?"0":""):copy&&field.Name=="ProductEKN"?null:article.Fields.GetValueOrDefault(field.Name));
            _fields.Rows[row].Tag=field.Name;
            if(field.Type=="ean")
                if(_fields.Rows[row].Cells[1] is DataGridViewTextBoxCell barcode)barcode.MaxInputLength=13;
            if(field.Name=="LabelTemplate") {
                _fields.Rows[row].Cells[0].Value="Привязка 1С";
                _fields.Rows[row].Cells[1].ReadOnly=true;
                var saved=article?.Templates??new();
                string[] profiles=templates?.Profiles??[];
                AddTemplate("Локальный макет рулона",_layoutChoices[0],templates?.Roll??[],saved.RollMxl);
                AddTemplate("Локальный макет поддона",_layoutChoices[1],templates?.Pallet??[],saved.PalletMxl);
                AddTemplate("Локальный профиль рулона",_layoutChoices[2],profiles,saved.RollProfile);
                AddTemplate("Локальный профиль поддона",_layoutChoices[3],profiles,saved.PalletProfile);
                AddTemplate("Макет рулона для авто",_layoutChoices[4],templates?.Roll??[],saved.AutoRollMxl);
                AddTemplate("Макет поддона для авто",_layoutChoices[5],templates?.Pallet??[],saved.AutoPalletMxl);
                AddTemplate("Профиль рулона для авто",_layoutChoices[6],profiles,saved.AutoRollProfile);
                AddTemplate("Профиль поддона для авто",_layoutChoices[7],profiles,saved.AutoPalletProfile);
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
        if(copy)_title.Text="КОПИЯ АРТИКУЛА";
        else if(article is not null)_title.Text="РЕДАКТИРОВАНИЕ АРТИКУЛА";
        _save.Click+=async(_,_)=>await SaveAsync();_cancel.Click+=(_,_)=>{if(!_busy)Closed?.Invoke();};
        Controls.AddRange([_title,_fields,_message,_save,_cancel]);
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
            var reply=await _create(new(fields,new(Value(0),Value(1),Value(2),Value(3),Value(4),Value(5),Value(6),Value(7))));
            if(IsDisposed)return;
            if(reply.Accepted){Saved?.Invoke();Closed?.Invoke();}else _message.Text=reply.Message;
        } catch(Exception ex){if(!IsDisposed)_message.Text="Сохранение не подтверждено. Обновите список перед повтором. "+ex.Message;}
        finally{if(!IsDisposed){_busy=false;_save.Enabled=_cancel.Enabled=_fields.Enabled=true;}}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_fields is null)return;
        _title.SetBounds(16,8,Math.Max(1,Width-32),44);
        _fields.SetBounds(12,64,Math.Max(1,Width-24),Math.Max(80,Height-240));
        _message.SetBounds(16,Height-164,Math.Max(1,Width-32),72);
        _save.SetBounds(Width-536,Height-76,256,56);_cancel.SetBounds(Width-268,Height-76,256,56);
    }
    internal async Task CheckEditingAsync(string code) {
        PerformLayout();LayoutAudit.Check(this);
        var product=_fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductEKN");
        if(product.Cells[1].ReadOnly||Convert.ToString(product.Cells[1].Value)!=code||_save.Size!=_cancel.Size)throw new InvalidOperationException("Edit mode did not expose EKN or keep equal action sizes.");
        _fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductCategory").Cells[1].Value="ПРАВКА АДМИНИСТРАТОРА";
        await SaveAsync();
    }
}
