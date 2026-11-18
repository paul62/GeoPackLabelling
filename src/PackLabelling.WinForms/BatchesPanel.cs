using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class BatchesPanel : UserControl {
    private const int PageSize=100;
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly Button _previous=Theme.Button("НАЗАД"),_next=Theme.Button("ДАЛЕЕ"),_refresh=Theme.Button("ОБНОВИТЬ");
    private readonly Label _status=Theme.Label("",16);
    private readonly DataGridView _grid=new() {
        Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
        RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,Font=Theme.Font(18),RowTemplate={Height=36}
    };
    private int _offset;
    private bool _loading;

    public BatchesPanel(EquipmentClient client,CancellationToken stop) {
        _client=client;_stop=stop;
        _grid.Columns.Add("EKN","EKN");
        _grid.Columns.Add("ProductCode","Артикул");
        _grid.Columns.Add("BatchNumber","Номер партии");
        _grid.Columns.Add("BatchDate","Дата партии");
        _grid.Columns.Add("Active","Активная");
        foreach(DataGridViewColumn column in _grid.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;

        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2};
        layout.RowStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.Absolute,52));
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1};
        footer.ColumnStyles.Add(new(SizeType.Absolute,164));
        footer.ColumnStyles.Add(new(SizeType.Absolute,164));
        footer.ColumnStyles.Add(new(SizeType.Percent,100));
        footer.ColumnStyles.Add(new(SizeType.Absolute,164));
        _previous.Dock=_next.Dock=_status.Dock=_refresh.Dock=DockStyle.Fill;
        footer.Controls.Add(_previous,0,0);footer.Controls.Add(_next,1,0);
        footer.Controls.Add(_status,2,0);footer.Controls.Add(_refresh,3,0);
        layout.Controls.Add(_grid,0,0);layout.Controls.Add(footer,0,1);
        Controls.Add(layout);
        _previous.Click+=async(_,_)=>await LoadAsync(Math.Max(0,_offset-PageSize));
        _next.Click+=async(_,_)=>await LoadAsync(_offset+PageSize);
        _refresh.Click+=async(_,_)=>await RefreshAsync();
        _previous.Enabled=_next.Enabled=false;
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
            foreach(var row in page.Rows)_grid.Rows.Add(row.ProductEkn??"",row.ProductCode,row.BatchNumber?.ToString()??"",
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
        await RefreshAsync();
        if(_grid.Rows.Count!=100||!_next.Enabled||_grid.Rows[0].Cells[0].Value as string!="000001")
            throw new InvalidOperationException("The batch list did not display EKN entries.");
        await LoadAsync(200);
        if(_grid.Rows.Count!=35||_next.Enabled||!_previous.Enabled)
            throw new InvalidOperationException("The batch list did not page the complete catalog.");
    }
}
