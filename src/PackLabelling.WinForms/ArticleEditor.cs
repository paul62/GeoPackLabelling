using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ArticleEditor : UserControl {
    private readonly DataGridView _fields=new();
    private readonly Label _title=Theme.Label("НОВЫЙ АРТИКУЛ",24),_message=Theme.Label("",18);
    private readonly Button _save=Theme.Button("СОХРАНИТЬ"),_cancel=Theme.Button("ОТМЕНА");
    private readonly Func<ManualArticleDraft,Task<UiReply>> _create;
    private bool _busy;
    public event Action? Closed;
    public event Action? Saved;
    public ArticleEditor(Func<ManualArticleDraft,Task<UiReply>> create,ArticleEditView? article=null) {
        _create=create;BackColor=Theme.Canvas;AutoScaleMode=AutoScaleMode.None;Name="ManualArticleEditor";
        _fields.AllowUserToAddRows=_fields.AllowUserToDeleteRows=false;_fields.RowHeadersVisible=false;
        _fields.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;_fields.Font=Theme.Font(18);_fields.RowTemplate.Height=48;_fields.ColumnHeadersHeight=48;
        _fields.BackgroundColor=Theme.Widget;_fields.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _fields.Columns.Add(new DataGridViewTextBoxColumn{Name="field",HeaderText="ПОЛЕ",ReadOnly=true,FillWeight=45});
        _fields.Columns.Add(new DataGridViewTextBoxColumn{Name="value",HeaderText="ЗНАЧЕНИЕ",FillWeight=55,MaxInputLength=250});
        foreach(var field in ArticleFields.All) {
            int row=_fields.Rows.Add(field.Caption+(field.Required?" *":""),article is null?(field.Type=="bool"?"0":""):article.Fields.GetValueOrDefault(field.Name));
            _fields.Rows[row].Tag=field.Name;_fields.Rows[row].Cells[1].ToolTipText=field.Type=="date"?"ГГГГ-ММ-ДД":field.Length>0?$"Не больше {field.Length} символов":field.Type is "int" or "bool"?"Целое неотрицательное число":"";
            if(article is not null&&field.Name=="ProductCode")_fields.Rows[row].Cells[1].ReadOnly=true;
        }
        _message.Text="* Обязательные поля. Дата партии: ГГГГ-ММ-ДД. Артикул сохраняется только на этом ПК.";
        if(article is not null){_title.Text="РЕДАКТИРОВАНИЕ АРТИКУЛА · "+article.ProductCode;_message.Text="Правка локального каталога. Рабочая партия и готовые этикетки не изменяются. После правки повторно подтвердите артикул и партию; чтение ERP обновляет её локальную копию.";}
        _save.Click+=async(_,_)=>await SaveAsync();_cancel.Click+=(_,_)=>{if(!_busy)Closed?.Invoke();};
        Controls.AddRange([_title,_fields,_message,_save,_cancel]);
    }
    private async Task SaveAsync() {
        if(_busy)return;_fields.EndEdit();
        var fields=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(DataGridViewRow row in _fields.Rows)fields[(string)row.Tag!]=Convert.ToString(row.Cells[1].Value);
        _busy=true;_save.Enabled=_cancel.Enabled=_fields.Enabled=false;
        try {
            var reply=await _create(new(fields));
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
        var product=_fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductCode");
        if(!product.Cells[1].ReadOnly||Convert.ToString(product.Cells[1].Value)!=code||_save.Size!=_cancel.Size)throw new InvalidOperationException("Edit mode does not preserve article identity or equal action sizes.");
        _fields.Rows.Cast<DataGridViewRow>().Single(r=>(string)r.Tag! =="ProductCategory").Cells[1].Value="ПРАВКА АДМИНИСТРАТОРА";
        await SaveAsync();
    }
}
