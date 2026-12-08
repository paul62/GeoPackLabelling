using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PrintedRollBatchForm : Form {
    private const int PageSize=100;
    private EquipmentClient _client=null!;
    private CancellationToken _stop;
    private int _offset;
    private bool _loading;
    public PrintedRollBatch? SelectedBatch {get;private set;}

    public PrintedRollBatchForm() => InitializeComponent();

    internal void Connect(EquipmentClient client,CancellationToken stop) {
        _client=client;
        _stop=stop;
        Shown+=async(_,_)=>await LoadAsync(0);
        _previous.Click+=async(_,_)=>await LoadAsync(_offset-PageSize);
        _next.Click+=async(_,_)=>await LoadAsync(_offset+PageSize);
        _grid.SelectionChanged+=(_,_)=>_confirm.Enabled=!_loading&&_grid.CurrentRow?.Tag is PrintedRollBatch;
        _confirm.Click+=(_,_)=>Confirm();
        _grid.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0)Confirm();};
    }

    private void Confirm() {
        if(_loading||_grid.CurrentRow?.Tag is not PrintedRollBatch batch)return;
        SelectedBatch=batch;
        DialogResult=DialogResult.OK;
        Close();
    }

    private async Task LoadAsync(int offset) {
        if(_loading||_stop.IsCancellationRequested)return;
        _loading=true;
        _confirm.Enabled=_previous.Enabled=_next.Enabled=false;
        bool retry=false;
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalBatches,Offset:Math.Max(0,offset),PageSize:PageSize),_stop);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.Batches is not {} page)throw new InvalidDataException(reply.Message);
            _grid.Rows.Clear();
            _offset=page.Offset;
            foreach(var batch in page.Rows) {
                if(batch.BatchNumber is not >0||batch.BatchDate is not {} date||date==DateOnly.MinValue)continue;
                string ekn=batch.ProductEkn??batch.ProductCode;
                if(string.IsNullOrWhiteSpace(ekn))continue;
                int index=_grid.Rows.Add(ekn,batch.BatchNumber,date.ToString("dd.MM.yyyy"),batch.Active?"●":"");
                _grid.Rows[index].Tag=new PrintedRollBatch(ekn,batch.BatchNumber.Value,date);
            }
            _previous.Enabled=_offset>0;
            _next.Enabled=_offset+page.Rows.Length<page.Total;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex) {
            if(!IsDisposed)retry=MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.RetryCancel,MessageBoxIcon.Error)==DialogResult.Retry;
        } finally {
            _loading=false;
            if(!IsDisposed)_confirm.Enabled=_grid.CurrentRow?.Tag is PrintedRollBatch;
        }
        if(retry)await LoadAsync(offset);
    }
}
