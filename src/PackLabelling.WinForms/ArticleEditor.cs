using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed partial class ArticleEditor : UserControl {
    private readonly Func<ManualArticleDraft,Task<UiReply>> _create=null!;
    private readonly Dictionary<string,DataGridViewCell> _values=new(StringComparer.Ordinal);
    private readonly string? _palletTemplate;
    private bool _busy;
    internal event Action? Saved;
    internal event Action? Closed;

    public ArticleEditor()=>InitializeComponent();

    internal ArticleEditor(Func<ManualArticleDraft,Task<UiReply>> create,ArticleEditView? article=null,bool copy=false,Action<ArticleEditView>? preview=null) : this() {
        _create=create;
        _palletTemplate=article?.Fields.GetValueOrDefault("PalletLabelTemplate");
        (string? Roll,string? Pallet)[] pairs=[
            ("EANCodeSingle","EANCodeGroup"),("SinglePackQuantity","GroupPackQuantity"),
            ("RollDimensions",null),("Mass1sqm","PalletNotify"),(null,"PalletNotifyEN")
        ];
        var specific=pairs.SelectMany(pair=>new[]{pair.Roll,pair.Pallet}).ToHashSet(StringComparer.Ordinal);
        AddHeading("ОБЩИЕ ДАННЫЕ","");
        var common=ArticleFields.All.Where(field=>!specific.Contains(field.Name)&&field.Name!="PalletLabelTemplate").ToArray();
        foreach(var rowFields in common.Chunk(2)) {
            var row=_fields.Rows[_fields.Rows.Add()];
            for(int i=0;i<rowFields.Length;i++)AddField(row,i,rowFields[i]);
            if(rowFields.Length==1)row.Cells[3].ReadOnly=true;
        }
        AddHeading("РУЛОН","ПОДДОН");
        foreach(var (roll,pallet) in pairs) {
            var row=_fields.Rows[_fields.Rows.Add()];
            AddPairField(row,0,roll);
            AddPairField(row,1,pallet);
        }
        void AddHeading(string left,string right) {
            var heading=_fields.Rows[_fields.Rows.Add(left,"",right,"")];
            heading.ReadOnly=true;
            heading.DefaultCellStyle.BackColor=Theme.BlueFill;
            heading.DefaultCellStyle.SelectionBackColor=Theme.BlueFill;
            heading.DefaultCellStyle.SelectionForeColor=Theme.Ink;
        }
        void AddPairField(DataGridViewRow row,int column,string? name) {
            if(name is null){row.Cells[column*2+1].ReadOnly=true;return;}
            AddField(row,column,ArticleFields.All.Single(field=>field.Name==name));
        }
        void AddField(DataGridViewRow row,int column,ArticleField field) {
            int valueColumn=2*column+1;
            row.Cells[valueColumn-1].Value=field.Name switch {
                "LabelTemplate"=>"Макет из 1С",
                "EANCodeSingle"=>"EAN",
                "EANCodeGroup"=>"Групповой EAN",
                "SinglePackQuantity" or "GroupPackQuantity"=>"Количество в упаковке",
                _=>field.Caption
            };
            string? value=article is null?(field.Type=="bool"?"0":""):copy&&field.Name=="ProductEKN"?null:article.Fields.GetValueOrDefault(field.Name);
            DataGridViewCell cell=row.Cells[valueColumn];
            if(field.Type=="bool") {
                cell=new DataGridViewCheckBoxCell{TrueValue="1",FalseValue="0"};
                value=value=="1"?"1":"0";
            } else if(field.Name=="QRErrorCorrection") {
                var combo=new DataGridViewComboBoxCell{FlatStyle=FlatStyle.Flat};
                combo.Items.AddRange("","L","M","Q","H");
                value=value is not null&&combo.Items.Contains(value)?value:"";
                cell=combo;
            }
            row.Cells[valueColumn]=cell;
            cell.Value=value;
            cell.ReadOnly=field.Name=="LabelTemplate";
            if(cell is DataGridViewTextBoxCell text&&field.Length>0)text.MaxInputLength=field.Length;
            _values.Add(field.Name,cell);
        }
        _preview.Visible=article is not null&&!copy&&preview is not null;
        _preview.Click+=(_,_)=>{if(article is not null&&!_busy)preview?.Invoke(article);};
        if(copy)_title.Text="КОПИЯ АРТИКУЛА";
        else if(article is not null)_title.Text="РЕДАКТИРОВАНИЕ АРТИКУЛА";
        _save.Click+=async(_,_)=>await SaveAsync();
        _cancel.Click+=(_,_)=>{if(!_busy)Closed?.Invoke();};
    }

    private async Task SaveAsync() {
        if(_busy)return;
        _fields.EndEdit();
        var fields=_values.ToDictionary(pair=>pair.Key,pair=>Convert.ToString(pair.Value.Value),StringComparer.Ordinal);
        fields["PalletLabelTemplate"]=_palletTemplate;
        _busy=true;_save.Enabled=_cancel.Enabled=_fields.Enabled=false;
        try {
            var reply=await _create(new(fields));
            if(IsDisposed)return;
            if(reply.Accepted){Saved?.Invoke();Closed?.Invoke();}else _message.Text=reply.Message;
        } catch(Exception ex){if(!IsDisposed)_message.Text="Сохранение не подтверждено. "+ex.Message;}
        finally{if(!IsDisposed){_busy=false;_save.Enabled=_cancel.Enabled=_fields.Enabled=true;}}
    }

    internal async Task CheckEditingAsync(string code) {
        PerformLayout();LayoutAudit.Check(this);
        if(_values["ProductEKN"].ReadOnly||Convert.ToString(_values["ProductEKN"].Value)!=code||_save.Size!=_cancel.Size||
            _values["EANCodeSingle"].RowIndex!=_values["EANCodeGroup"].RowIndex||
            _values["SinglePackQuantity"].RowIndex!=_values["GroupPackQuantity"].RowIndex)
            throw new InvalidOperationException("Article fields and packaging rows are not aligned.");
        _values["ProductCategory"].Value="ПРАВКА АДМИНИСТРАТОРА";
        await SaveAsync();
    }
}
