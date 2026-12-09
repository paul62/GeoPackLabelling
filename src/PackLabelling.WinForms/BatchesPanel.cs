using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.WinForms;

internal sealed partial class BatchesPanel : UserControl {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private const int PageSize=100;
    private EquipmentClient _client = null!;
    private CancellationToken _stop;
    private readonly System.Windows.Forms.Timer _erpTimer=new(){Interval=10000};
    private int _offset;
    private bool _loading;
    private bool _deleting;
    private bool _readingErp;
    private bool _batchActionVisible;
    private bool _manualSelectionAvailable;
    private ProductData? _currentErpBatch;
    internal event Action? ViewedBatchChanged;
    public event Func<Task>? BatchCheckRequested;
    public event Func<BatchTableRow,bool,Task>? BatchSelectionRequested;

    public BatchesPanel() => InitializeComponent();

    internal void Connect(EquipmentClient client, CancellationToken stop)
    {
        _client=client;_stop=stop;
        _previous.Click+=async(_,_)=>await LoadAsync(Math.Max(0,_offset-PageSize));
        _next.Click+=async(_,_)=>await LoadAsync(_offset+PageSize);
        _refresh.Click+=async(_,_)=>await Task.WhenAll(RefreshAsync(),RefreshErpAsync());
        _add.Click+=async(_,_)=>await AddBatchAsync();
        _delete.Click+=async(_,_)=>await DeleteBatchAsync();
        _checkBatch.Click+=async(_,_)=>{if(BatchCheckRequested is {} check)await check();};
        _chooseErp.Click+=async(_,_)=>await SelectAsync(CurrentErpRow,true);
        _chooseLocal.Click+=async(_,_)=>await SelectAsync(SelectedLocalRow,false);
        _grid.MultiSelect=false;
        _grid.CurrentCellChanged+=(_,_)=>{
            UpdateSelectionActions();
            if(!_loading)ViewedBatchChanged?.Invoke();
        };
        _grid.CellDoubleClick+=async(_,e)=>{if(e.RowIndex>=0)await SelectAsync(_grid.Rows[e.RowIndex].Tag as BatchTableRow,false);};
        _erpTimer.Tick+=async(_,_)=>await RefreshErpAsync();
        _responsiveLayout.Start(
            (_erp, new Rectangle(0, 0, 1100, 78)),
            (_erpTitle, new Rectangle(12, 6, 1076, 24)),
            (_erpBatch, new Rectangle(12, 32, 1076, 38)),
            (_checkBatch, new Rectangle(816, 17, 272, 44)),
            (_chooseErp, new Rectangle(616, 17, 192, 44)),
            (_grid, new Rectangle(0, 86, 1100, 504)),
            (_previous, new Rectangle(0, 598, 132, 44)),
            (_next, new Rectangle(140, 598, 132, 44)),
            (_status, new Rectangle(280, 598, 204, 44)),
            (_chooseLocal, new Rectangle(492, 598, 132, 44)),
            (_add, new Rectangle(632, 598, 188, 44)),
            (_delete, new Rectangle(828, 598, 132, 44)),
            (_refresh, new Rectangle(968, 598, 132, 44)));
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e); if (!_responsiveLayout.IsReady) return;
        const int gap=8,buttonHeight=44;
        const int erpHeight=78;
        int buttonWidth=Math.Clamp((ClientSize.Width-6*gap-56)/7,1,156);
        int footerTop=ClientSize.Height-buttonHeight-gap;
        int refreshLeft=ClientSize.Width-buttonWidth;
        int deleteLeft=refreshLeft-buttonWidth-gap,addWidth=buttonWidth+56,addLeft=deleteLeft-addWidth-gap;
        int chooseLeft=addLeft-buttonWidth-gap,nextLeft=chooseLeft-buttonWidth-gap,previousLeft=nextLeft-buttonWidth-gap;
        _responsiveLayout.SetBounds(_erp, 0,0,ClientSize.Width,erpHeight);
        int checkLeft=ClientSize.Width-284;
        int chooseErpLeft=(_batchActionVisible?checkLeft-gap:ClientSize.Width-12)-192;
        int erpTextWidth=Math.Max(1,chooseErpLeft-24);
        _responsiveLayout.SetBounds(_erpTitle, 12,6,erpTextWidth,24);
        _responsiveLayout.SetBounds(_erpBatch, 12,32,erpTextWidth,38);
        _responsiveLayout.SetBounds(_checkBatch,checkLeft,17,272,44);
        _responsiveLayout.SetBounds(_chooseErp,chooseErpLeft,17,192,44);
        _responsiveLayout.SetBounds(_grid, 0,erpHeight+gap,ClientSize.Width,Math.Max(1,footerTop-erpHeight-2*gap));
        _responsiveLayout.SetBounds(_previous, previousLeft,footerTop,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_next, nextLeft,footerTop,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_status, 0,footerTop,Math.Max(1,previousLeft-gap),buttonHeight);
        _responsiveLayout.SetBounds(_chooseLocal,chooseLeft,footerTop,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_add, addLeft,footerTop,addWidth,buttonHeight);
        _responsiveLayout.SetBounds(_delete, deleteLeft,footerTop,buttonWidth,buttonHeight);
        _responsiveLayout.SetBounds(_refresh, refreshLeft,footerTop,buttonWidth,buttonHeight);
    }
    internal void ObserveBatchRequest(bool available,bool busy,bool canSelect) {
        _checkBatch.Enabled=available&&!busy;
        _manualSelectionAvailable=canSelect&&!busy;
        UpdateSelectionActions();
        if(_batchActionVisible==available)return;
        _batchActionVisible=available;
        _checkBatch.Visible=available;
        PerformLayout();
    }
    internal BatchTableRow? SelectedLocalRow=>_grid.CurrentRow?.Tag as BatchTableRow;
    private BatchTableRow? CurrentErpRow=>_currentErpBatch is {} batch&&int.TryParse(batch.Batch,out int number)?
        new(batch.Code,batch.Code,number,batch.BatchDate,false):null;
    private static bool CanChoose(BatchTableRow? row)=>row is {ProductEkn.Length:>0,BatchNumber:>0,BatchDate:{} date}&&date!=DateOnly.MinValue;
    internal void ShowBatchProblem(string? message) {
        _erpTitle.Text=string.IsNullOrWhiteSpace(message)?"Текущая партия в 1С":message;
        _erpTitle.ForeColor=string.IsNullOrWhiteSpace(message)?Theme.Ink:Theme.Red;
    }
    private void UpdateSelectionActions() {
        _chooseErp.Enabled=_manualSelectionAvailable&&!_deleting&&CanChoose(CurrentErpRow);
        _chooseLocal.Enabled=_manualSelectionAvailable&&!_loading&&!_deleting&&CanChoose(SelectedLocalRow);
        _delete.Enabled=_manualSelectionAvailable&&!_loading&&!_deleting&&SelectedLocalRow is {Id:>0};
    }
    private async Task SelectAsync(BatchTableRow? row,bool fromErp) {
        if(_manualSelectionAvailable&&!_deleting&&(fromErp||!_loading)&&row is not null&&CanChoose(row)&&BatchSelectionRequested is {} choose)
            await choose(row,fromErp);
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
        } finally {_readingErp=false;if(!IsDisposed)UpdateSelectionActions();}
    }

    private async Task AddBatchAsync() {
        string? selectedEkn = Convert.ToString(_grid.CurrentRow?.Cells[0].Value);
        using var form = new AddBatchForm(_client, _stop, _currentErpBatch, selectedEkn);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        await LoadAsync(0,form.Registration?.Id);
        if(form.Registration is {Created:false}) {
            _status.ForeColor=Theme.Ink;
            _status.Text="Партия уже существует.";
        }
    }
    private async Task DeleteBatchAsync() {
        if(!_delete.Enabled||SelectedLocalRow is not {Id:>0} row)return;
        string message=$"Удалить партию {row.BatchNumber} от {row.BatchDate:dd.MM.yyyy}?\nEKN {row.ProductEkn??row.ProductCode}";
        if(MessageBox.Show(this,message,"Удаление партии",MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        _deleting=true;UpdateSelectionActions();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.DeleteLocalBatch,BatchId:row.Id),_stop);
            if(!reply.Accepted)throw new InvalidOperationException(reply.Message);
            await RefreshAsync();
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed)ShowBatchProblem(ex.Message);}
        finally{_deleting=false;if(!IsDisposed)UpdateSelectionActions();}
    }

    internal Task RefreshAsync()=>LoadAsync(_offset);
    private async Task LoadAsync(int offset,long? focusId=null) {
        if(_loading||_stop.IsCancellationRequested||IsDisposed)return;
        _loading=true;
        _previous.Enabled=_next.Enabled=_refresh.Enabled=false;
        UpdateSelectionActions();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalBatches,Offset:offset,PageSize:PageSize,BatchId:focusId),_stop);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.Batches is not {} page)throw new InvalidDataException(reply.Message);
            long? selected=focusId??SelectedLocalRow?.Id;
            _offset=page.Offset;
            _grid.Rows.Clear();
            foreach(var row in page.Rows) {
                int index=_grid.Rows.Add(row.ProductEkn??"",row.BatchNumber?.ToString()??"",
                    row.BatchDate?.ToString("dd.MM.yyyy")??"",row.Active?"●":"");
                _grid.Rows[index].Tag=row;
            }
            var current=_grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>row.Tag is BatchTableRow batch&&batch.Id==selected)
                ??_grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>row.Tag is BatchTableRow {Active:true});
            if(current is not null)_grid.CurrentCell=current.Cells[0];
            _status.ForeColor=Theme.Ink;
            _status.Text=page.Total==0?"0":$"{_offset+1}–{_offset+page.Rows.Length} из {page.Total}";
            _previous.Enabled=_offset>0;
            _next.Enabled=_offset+page.Rows.Length<page.Total;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) {
            if(!IsDisposed){_status.ForeColor=Theme.Red;_status.Text=ex.Message;}
        } finally {
            _loading=false;
            if(!IsDisposed){_refresh.Enabled=true;UpdateSelectionActions();ViewedBatchChanged?.Invoke();}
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
        await LoadAsync(0);
        if(_grid.Rows.Count!=100||!_next.Enabled||_grid.Rows[0].Cells[0].Value as string!="000001")
            throw new InvalidOperationException("The batch list did not display EKN entries.");
        await LoadAsync(200);
        if(_grid.Rows.Count!=35||_next.Enabled||!_previous.Enabled)
            throw new InvalidOperationException("The batch list did not page the complete catalog.");
        using var local=new ComboBox();
        await AddBatchForm.LoadArticlesAsync(local,_client,_stop,null,"000235");
        if(local.Items.Count!=235||local.SelectedItem is not ArticleChoice {Ekn:"000235"})
            throw new InvalidOperationException("A local article on the last page must be selectable without 1C.");
        using var imported=new ComboBox();
        await AddBatchForm.LoadArticlesAsync(imported,_client,_stop,new("ABC999","Новый артикул","1",DateOnly.MinValue),"000235");
        if(imported.Items.Count!=236||imported.SelectedItem is not ArticleChoice {Ekn:"ABC999",Source:PreviewArticleSource.ErpCurrent})
            throw new InvalidOperationException("The current 1C article must be available before its first local batch.");
    }
    protected override void Dispose(bool disposing){if(disposing)_erpTimer.Dispose();base.Dispose(disposing);}
}
