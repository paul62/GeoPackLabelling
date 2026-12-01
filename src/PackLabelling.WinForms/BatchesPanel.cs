using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.WinForms;

internal sealed class BatchesPanel : UserControl {
    private const int PageSize=100;
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly Button _previous=Theme.Button("НАЗАД"),_next=Theme.Button("ДАЛЕЕ"),_refresh=Theme.Button("ОБНОВИТЬ");
    private readonly Button _add=Theme.Button("ДОБАВИТЬ ПАРТИЮ");
    private readonly Button _checkBatch=Theme.Button("ПРОВЕРИТЬ ПАРТИЮ");
    private readonly BorderPanel _erp=new(){Name="CurrentErpBatch"};
    private readonly Label _erpTitle=Theme.Label("Текущая партия в 1С",16,true),_erpBatch=Theme.Label("—",18);
    private readonly System.Windows.Forms.Timer _erpTimer=new(){Interval=10000};
    private readonly Label _status=Theme.Label("",16);
    private readonly DataGridView _grid=new() {
        ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
        ColumnHeadersHeight=48,ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,Font=Theme.Font(18),RowTemplate={Height=36}
    };
    private int _offset;
    private bool _loading;
    private bool _readingErp;
    private bool _batchActionVisible;
    private ProductData? _currentErpBatch;
    public event Func<Task>? BatchCheckRequested;

    public BatchesPanel(EquipmentClient client,CancellationToken stop) {
        _client=client;_stop=stop;
        _grid.Columns.Add("EKN","EKN");
        _grid.Columns.Add("BatchNumber","Номер партии");
        _grid.Columns.Add("BatchDate","Дата партии");
        _grid.Columns.Add("Active","Активная");
        foreach(DataGridViewColumn column in _grid.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;

        _erp.Controls.AddRange([_erpTitle,_erpBatch,_checkBatch]);
        Controls.AddRange([_erp,_grid,_previous,_next,_status,_refresh,_add]);
        _previous.Click+=async(_,_)=>await LoadAsync(Math.Max(0,_offset-PageSize));
        _next.Click+=async(_,_)=>await LoadAsync(_offset+PageSize);
        _refresh.Click+=async(_,_)=>await Task.WhenAll(RefreshAsync(),RefreshErpAsync());
        _add.Click+=(_,_)=>AddBatch();
        _checkBatch.Visible=false;
        _checkBatch.Click+=async(_,_)=>{if(BatchCheckRequested is {} check)await check();};
        _erpTimer.Tick+=async(_,_)=>await RefreshErpAsync();
        _previous.Enabled=_next.Enabled=false;
    }

    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;
        const int gap=8,buttonHeight=44;
        const int erpHeight=78;
        int buttonWidth=Math.Clamp((ClientSize.Width-5*gap)/4,1,156);
        int footerTop=ClientSize.Height-buttonHeight-gap;
        int nextLeft=buttonWidth+gap,refreshLeft=ClientSize.Width-buttonWidth;
        int addWidth=Math.Min(222,Math.Max(buttonWidth,ClientSize.Width/4)),addLeft=refreshLeft-addWidth-gap;
        int statusLeft=nextLeft+buttonWidth+gap;
        _erp.SetBounds(0,0,ClientSize.Width,erpHeight);
        int erpTextWidth=Math.Max(1,ClientSize.Width-(_batchActionVisible?308:24));
        _erpTitle.SetBounds(12,6,erpTextWidth,24);
        _erpBatch.SetBounds(12,32,erpTextWidth,38);
        _checkBatch.SetBounds(ClientSize.Width-284,17,272,44);
        _grid.SetBounds(0,erpHeight+gap,ClientSize.Width,Math.Max(1,footerTop-erpHeight-2*gap));
        _previous.SetBounds(0,footerTop,buttonWidth,buttonHeight);
        _next.SetBounds(nextLeft,footerTop,buttonWidth,buttonHeight);
        _status.SetBounds(statusLeft,footerTop,Math.Max(1,addLeft-statusLeft-gap),buttonHeight);
        _add.SetBounds(addLeft,footerTop,addWidth,buttonHeight);
        _refresh.SetBounds(refreshLeft,footerTop,buttonWidth,buttonHeight);
    }
    internal void ObserveBatchRequest(bool available,bool busy) {
        _checkBatch.Enabled=available&&!busy;
        if(_batchActionVisible==available)return;
        _batchActionVisible=available;
        _checkBatch.Visible=available;
        PerformLayout();
    }
    internal void SetProductionActive(bool active) {
        if(_erpTimer.Enabled==active)return;
        _erpTimer.Enabled=active;
        if(active)_=RefreshErpAsync();
    }
    private async Task RefreshErpAsync() {
        if(_readingErp||!_erpTimer.Enabled||_stop.IsCancellationRequested||IsDisposed)return;
        _readingErp=true;
        try {
            var batch=await _client.ReadCurrentErpBatchAsync(_stop);
            if(IsDisposed||!_erpTimer.Enabled)return;
            _currentErpBatch=batch;
            _erpBatch.ForeColor=Theme.Ink;
            _erpBatch.Text=batch is null?"Текущей партии нет.":
                $"EKN {batch.Code}  ·  {batch.Name}  ·  Партия {(string.IsNullOrEmpty(batch.Batch)?"—":batch.Batch)}  ·  {(batch.BatchDate==DateOnly.MinValue?"—":batch.BatchDate.ToString("dd.MM.yyyy"))}";
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
        catch(Exception ex) {
            if(IsDisposed||!_erpTimer.Enabled)return;
            _currentErpBatch=null;
            _erpBatch.ForeColor=Theme.Red;
            _erpBatch.Text=ex is OperationCanceledException?"Удалённая БД не ответила.":ex.Message;
        } finally {_readingErp=false;}
    }

    private void AddBatch() {
        var current=_currentErpBatch;
        string? selectedEkn=Convert.ToString(_grid.CurrentRow?.Cells[0].Value);
        using var form=new Form{Text="Добавить партию",ClientSize=new(590,228),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,BackColor=Theme.Canvas};
        var article=new ComboBox{Font=Theme.ActionFont,DropDownStyle=ComboBoxStyle.DropDownList,Enabled=false};
        var number=new NumericUpDown{Font=Theme.ActionFont,Minimum=1,Maximum=int.MaxValue};
        var date=new DateTimePicker{Font=Theme.ActionFont,Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy"};
        void Field(string title,Control input,int y) {
            var caption=Theme.Label(title,16);caption.SetBounds(12,y,146,30);
            input.SetBounds(160,y,form.ClientSize.Width-172,30);
            form.Controls.AddRange([caption,input]);
        }
        Field("Артикул (EKN)",article,12);Field("Номер партии",number,50);Field("Дата партии",date,88);
        var status=Theme.Label("Загрузка артикулов…",14);status.SetBounds(12,123,566,43);
        var save=Theme.Button("Добавить");save.SetBounds(12,172,278,44);save.Enabled=false;
        var cancel=Theme.Button("Отмена");cancel.DialogResult=DialogResult.Cancel;cancel.SetBounds(300,172,278,44);
        form.Controls.AddRange([status,save,cancel]);form.AcceptButton=save;form.CancelButton=cancel;
        article.SelectedIndexChanged+=(_,_)=>{
            var choice=article.SelectedItem as ArticleChoice;
            save.Enabled=choice is not null;
            var batch=choice?.Source==PreviewArticleSource.ErpCurrent?current:null;
            number.Value=int.TryParse(batch?.Batch,out int initial)&&initial>0?initial:1;
            var batchDate=batch?.BatchDate.ToDateTime(TimeOnly.MinValue);
            date.Value=batchDate is {} value&&value>=date.MinDate&&value<=date.MaxDate?value:DateTime.Today;
        };
        form.Shown+=async(_,_)=>{
            try {
                await LoadBatchArticlesAsync(article,current,selectedEkn);
                if(form.IsDisposed)return;
                article.Enabled=article.Items.Count>0;
                status.Text=article.Enabled?"":"Нет доступных артикулов.";
            } catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
              catch(Exception ex){if(!form.IsDisposed){status.ForeColor=Theme.Red;status.Text=ex.Message;}}
        };
        save.Click+=async(_,_)=>{
            if(article.SelectedItem is not ArticleChoice {Ekn:{} ekn})return;
            article.Enabled=save.Enabled=cancel.Enabled=false;
            try {
                var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.AddLocalBatch,ProductEkn:ekn,
                    BatchNumber:number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),BatchDate:DateOnly.FromDateTime(date.Value)),_stop);
                if(form.IsDisposed)return;
                if(!reply.Accepted)throw new InvalidDataException(reply.Message);
                form.DialogResult=DialogResult.OK;
            } catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
              catch(Exception ex){if(!form.IsDisposed){status.ForeColor=Theme.Red;status.Text=ex.Message;}}
            finally {if(!form.IsDisposed)article.Enabled=save.Enabled=cancel.Enabled=true;}
        };
        if(form.ShowDialog(this)==DialogResult.OK)_=RefreshAsync();
    }

    private async Task LoadBatchArticlesAsync(ComboBox list,ProductData? current,string? selectedEkn) {
        var choices=new Dictionary<string,ArticleChoice>(StringComparer.Ordinal);
        if(current is not null&&ArticleProductionRepository.ValidEkn(current.Code))
            choices.Add(current.Code,new(current.Code,current.Name,PreviewArticleSource.ErpCurrent));
        await foreach(var choice in ArticleChoice.ReadLocalAsync(_client,_stop)) {
            if(list.IsDisposed)return;
            if(choice.Ekn is {} ekn&&ArticleProductionRepository.ValidEkn(ekn))choices.TryAdd(ekn,choice);
        }
        if(list.IsDisposed)return;
        list.Items.AddRange(choices.Values.OrderBy(c=>c.Ekn,StringComparer.Ordinal).ToArray());
        list.SelectedItem=choices.GetValueOrDefault(current?.Code??"")??choices.GetValueOrDefault(selectedEkn??"");
    }

    internal Task RefreshAsync()=>LoadAsync(0);
    private async Task LoadAsync(int offset) {
        if(_loading||_stop.IsCancellationRequested||IsDisposed)return;
        _loading=true;
        _previous.Enabled=_next.Enabled=_refresh.Enabled=false;
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalBatches,Offset:offset,PageSize:PageSize),_stop);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.Batches is not {} page)throw new InvalidDataException(reply.Message);
            _offset=page.Offset;
            _grid.Rows.Clear();
            foreach(var row in page.Rows)_grid.Rows.Add(row.ProductEkn??"",row.BatchNumber?.ToString()??"",
                row.BatchDate?.ToString("dd.MM.yyyy")??"",row.Active?"●":"");
            _status.ForeColor=Theme.Ink;
            _status.Text=page.Total==0?"0":$"{_offset+1}–{_offset+page.Rows.Length} из {page.Total}";
            _previous.Enabled=_offset>0;
            _next.Enabled=_offset+page.Rows.Length<page.Total;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) {
            if(!IsDisposed){_status.ForeColor=Theme.Red;_status.Text=ex.Message;}
        } finally {
            _loading=false;
            if(!IsDisposed)_refresh.Enabled=true;
        }
    }

    internal async Task CheckAsync() {
        LayoutAudit.Check(this);
        LayoutAudit.Check(_erp);
        if(!_erpTimer.Enabled||_erpTimer.Interval!=10000||_currentErpBatch is null||
            !_erpBatch.Text.Contains(_currentErpBatch.Code,StringComparison.Ordinal)||!_add.Visible)
            throw new InvalidOperationException("The current ERP batch or its registration button is missing.");
        if(_grid.ColumnHeadersHeight<TextRenderer.MeasureText("Номер партии",_grid.Font).Height+8)
            throw new InvalidOperationException("Batch table headers are clipped.");
        await RefreshAsync();
        if(_grid.Rows.Count!=100||!_next.Enabled||_grid.Rows[0].Cells[0].Value as string!="000001")
            throw new InvalidOperationException("The batch list did not display EKN entries.");
        await LoadAsync(200);
        if(_grid.Rows.Count!=35||_next.Enabled||!_previous.Enabled)
            throw new InvalidOperationException("The batch list did not page the complete catalog.");
        using var local=new ComboBox();
        await LoadBatchArticlesAsync(local,null,"000235");
        if(local.Items.Count!=235||local.SelectedItem is not ArticleChoice {Ekn:"000235"})
            throw new InvalidOperationException("A local article on the last page must be selectable without 1C.");
        using var imported=new ComboBox();
        await LoadBatchArticlesAsync(imported,new("ABC999","Новый артикул","1",DateOnly.MinValue),"000235");
        if(imported.Items.Count!=236||imported.SelectedItem is not ArticleChoice {Ekn:"ABC999",Source:PreviewArticleSource.ErpCurrent})
            throw new InvalidOperationException("The current 1C article must be available before its first local batch.");
    }
    protected override void Dispose(bool disposing){if(disposing)_erpTimer.Dispose();base.Dispose(disposing);}
}
