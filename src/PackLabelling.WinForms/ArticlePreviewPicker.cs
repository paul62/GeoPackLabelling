using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ArticlePreviewPicker : Form {
    private readonly EquipmentClient _client;private readonly MarkerId _marker;
    private readonly string? _templateFile;
    private readonly CancellationTokenSource _stop=new();
    private readonly ComboBox _source=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(20)};
    private readonly TextBox _code=new(){Font=Theme.Font(20),MaxLength=8,PlaceholderText="Код локального артикула"};
    private readonly Button _find=Theme.Button("НАЙТИ"),_previous=Theme.Button("НАЗАД"),_next=Theme.Button("ДАЛЕЕ"),_choose=Theme.Button("ЗАПОЛНИТЬ"),_cancel=Theme.Button("ОТМЕНА");
    private readonly Label _title=Theme.Label("ЗАПОЛНИТЬ ШАБЛОН ДАННЫМИ",24),_status=Theme.Label("",18),_page=Theme.Label("",17);
    private readonly DataGridView _grid=new(){ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=Theme.Font(18)};
    private bool _busy;private int _offset;private long _total;private ArticlePreviewData? _erp;
    public ArticlePreviewData? Selected {get;private set;}
    public ArticlePreviewPicker(EquipmentClient client,MarkerId marker,string? templateFile=null) {
        _client=client;_marker=marker;_templateFile=templateFile;Text="Выбор данных для макета";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;StartPosition=FormStartPosition.CenterParent;
        ClientSize=new(1100,650);MinimumSize=new(850,550);MaximizeBox=false;MinimizeBox=false;
        _source.Items.AddRange(["Локальные артикулы","Текущая продукция ERP"]);_source.SelectedIndex=0;
        foreach(string name in new[]{"Артикул","Продукт","Партия","Дата партии"})_grid.Columns.Add(name,name);
        _grid.Columns[1].FillWeight=300;_grid.RowTemplate.Height=40;_grid.ColumnHeadersHeight=40;
        _source.SelectedIndexChanged+=async(_,_)=>{_offset=0;await LoadAsync();};
        _previous.Click+=async(_,_)=>{_offset=Math.Max(0,_offset-100);await LoadAsync();};
        _next.Click+=async(_,_)=>{_offset+=100;await LoadAsync();};
        _find.Click+=async(_,_)=>await ChooseAsync(_code.Text.Trim());
        _code.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await ChooseAsync(_code.Text.Trim());}};
        _choose.Click+=async(_,_)=>await ChooseAsync();_grid.CellDoubleClick+=async(_,e)=>{if(e.RowIndex>=0)await ChooseAsync();};
        _cancel.Click+=(_,_)=>{DialogResult=DialogResult.Cancel;Close();};CancelButton=_cancel;
        Controls.AddRange([_title,_source,_code,_find,_status,_grid,_previous,_next,_page,_choose,_cancel]);
        Shown+=async(_,_)=>await LoadAsync();
    }
    private void Busy(bool value) {
        _busy=value;_source.Enabled=_grid.Enabled=!value;bool local=_source.SelectedIndex==0;
        _code.Enabled=_find.Enabled=!value&&local;_previous.Enabled=!value&&local&&_offset>0;_next.Enabled=!value&&local&&_offset+_grid.Rows.Count<_total;
        _choose.Enabled=!value&&_grid.CurrentRow is not null;
    }
    private async Task LoadAsync() {
        if(_busy)return;Busy(true);_erp=null;_grid.Rows.Clear();_status.Text="Чтение данных…";
        try {
            if(_source.SelectedIndex==0) {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:_offset,PageSize:100),_stop.Token);
                if(!reply.Accepted||reply.Articles is not {} table)throw new InvalidDataException(reply.Message);
                if(IsDisposed)return;_total=table.Total;
                string? Value(string?[] row,string key){int i=Array.IndexOf(table.Columns,key);return i<0?null:row[i];}
                foreach(var row in table.Rows) {
                    string code=Value(row,"ProductCode")??"";
                    string name=string.Join(" ",new[]{Value(row,"ProductCategory"),Value(row,"ProductMark"),Value(row,"ProductType")}.Where(v=>!string.IsNullOrWhiteSpace(v)));
                    int i=_grid.Rows.Add(code,name,Value(row,"BatchNumber"),Value(row,"BatchDate"));_grid.Rows[i].Tag=code;
                }
                _page.Text=$"{(_total==0?0:_offset+1)}–{_offset+_grid.Rows.Count} из {_total}";
                _status.Text="Выберите строку или введите точный код артикула. Рабочая партия линии не изменяется.";
            } else {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:_marker,PreviewSource:PreviewArticleSource.ErpCurrent,PreviewTemplate:_templateFile),_stop.Token);
                if(!reply.Accepted||reply.ArticlePreview is null)throw new InvalidDataException(reply.Message);
                if(IsDisposed)return;_erp=reply.ArticlePreview;var p=_erp.Product;
                _grid.Rows.Add(p.Code,p.Name,p.Batch,p.BatchDate.ToString("dd.MM.yyyy"));_total=1;_page.Text="ERP · 1 строка";
                _status.Text="Текущая продукция ERP прочитана. Заполнение макета не сохраняет её в рабочую партию.";
            }
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception ex){if(!IsDisposed){_status.Text=ex.Message;_page.Text="";_total=0;}}
        finally{if(!IsDisposed)Busy(false);}
    }
    private async Task ChooseAsync(string? code=null) {
        if(_busy)return;
        if(_source.SelectedIndex==1){if(_erp is not null){Selected=_erp;DialogResult=DialogResult.OK;Close();}return;}
        code??=_grid.CurrentRow?.Tag as string;if(string.IsNullOrWhiteSpace(code))return;
        Busy(true);
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:_marker,ProductCode:code,PreviewSource:PreviewArticleSource.Local,PreviewTemplate:_templateFile),_stop.Token);
            if(!reply.Accepted||reply.ArticlePreview is null)throw new InvalidDataException(reply.Message);
            if(IsDisposed)return;Selected=reply.ArticlePreview;DialogResult=DialogResult.OK;Close();
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception ex){if(!IsDisposed)_status.Text=ex.Message;}
        finally{if(!IsDisposed)Busy(false);}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;int w=ClientSize.Width,h=ClientSize.Height;
        _title.SetBounds(12,8,w-24,36);_source.SetBounds(12,56,260,40);_code.SetBounds(284,56,240,40);_find.SetBounds(536,48,160,56);
        _status.SetBounds(12,108,w-24,48);_grid.SetBounds(12,168,w-24,Math.Max(80,h-260));
        const int button=160;int right=w-12-2*button-8;
        _previous.SetBounds(12,h-76,button,56);_next.SetBounds(20+button,h-76,button,56);
        _page.SetBounds(28+2*button,h-76,Math.Max(1,right-(28+2*button)-8),56);
        _choose.SetBounds(right,h-76,button,56);_cancel.SetBounds(right+button+8,h-76,button,56);
    }
    internal void CheckLayout() {
        PerformLayout();var controls=Controls.Cast<Control>().ToArray();
        foreach(var control in controls)if(!ClientRectangle.Contains(control.Bounds))throw new InvalidOperationException("Article picker control clipped.");
        for(int i=0;i<controls.Length;i++)for(int j=i+1;j<controls.Length;j++)if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))throw new InvalidOperationException("Article picker controls overlap.");
    }
    internal async Task CheckSourcesAsync() {
        if(!_client.IsFormTest)return;
        await LoadAsync();
        if(_grid.Rows.Count!=100||_total!=235||!_next.Enabled)throw new InvalidOperationException("Local preview picker did not page the complete catalog.");
        _offset=100;await LoadAsync();
        if((_grid.Rows[0].Tag as string)!="00000101")throw new InvalidOperationException("Preview picker lost local page codes.");
        _busy=true;_source.SelectedIndex=1;_busy=false;await LoadAsync();
        if(_grid.Rows.Count!=1||_erp?.Source!=PreviewArticleSource.ErpCurrent)throw new InvalidOperationException("Preview picker did not display the current ERP row.");
        var shown=_erp;await ChooseAsync();
        if(!ReferenceEquals(shown,Selected))throw new InvalidOperationException("ERP selection reread or replaced the displayed candidate.");
    }
    protected override void Dispose(bool disposing){if(disposing&&!IsDisposed){_stop.Cancel();_stop.Dispose();}base.Dispose(disposing);}
}
