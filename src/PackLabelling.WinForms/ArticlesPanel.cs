using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class ArticlesPanel : Panel {
    private readonly EquipmentClient _client;
    private readonly CancellationToken _stop;
    private readonly Func<string,Task> _select;
    private readonly Func<bool> _canSelect;
    private readonly DataGridView _grid=new();
    private readonly Label _heading=Theme.Label("ЛОКАЛЬНАЯ БАЗА · АРТИКУЛЫ",24);
    private readonly Label _count=Theme.Label("",18);
    private readonly Button _refresh=Theme.Button("ОБНОВИТЬ"),_previous=Theme.Button("НАЗАД"),
        _next=Theme.Button("ДАЛЕЕ"),_choose=Theme.Button("ВЫБРАТЬ");
    private ArticleTablePage? _page;
    private int _offset;
    private bool _busy;
    private const int PageSize=100;
    public ArticlesPanel(EquipmentClient client,CancellationToken stop,Func<string,Task> select,Func<bool> canSelect) {
        _client=client;_stop=stop;_select=select;_canSelect=canSelect;BackColor=Theme.Canvas;
        _grid.ReadOnly=true;_grid.AllowUserToAddRows=false;_grid.AllowUserToDeleteRows=false;
        _grid.RowHeadersVisible=false;_grid.MultiSelect=false;_grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;_grid.ScrollBars=ScrollBars.Both;
        _grid.Font=Theme.Font(16);_grid.RowTemplate.Height=40;_grid.ColumnHeadersHeight=44;_grid.BackgroundColor=Theme.Widget;
        _refresh.Click+=async(_,_)=>await RefreshAsync();
        _previous.Click+=async(_,_)=>{_offset=Math.Max(0,_offset-PageSize);await RefreshAsync();};
        _next.Click+=async(_,_)=>{_offset+=PageSize;await RefreshAsync();};
        _choose.Click+=async(_,_)=>await SelectAsync();
        _grid.CellDoubleClick+=async(_,_)=>await SelectAsync();
        Controls.AddRange([_heading,_count,_grid,_refresh,_previous,_next,_choose]);
        UpdateButtons();
    }
    public async Task RefreshAsync() {
        if(_busy || _stop.IsCancellationRequested)return;
        _busy=true;UpdateButtons();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:_offset,PageSize:PageSize),_stop);
            if(IsDisposed || _stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.Articles is null)throw new InvalidDataException(reply.Message);
            _page=reply.Articles;
            _grid.SuspendLayout();
            try {
                _grid.Columns.Clear();_grid.Rows.Clear();
                foreach(var col in _page.Columns)_grid.Columns.Add(new DataGridViewTextBoxColumn{Name=col,HeaderText=col,Width=190,SortMode=DataGridViewColumnSortMode.NotSortable});
                foreach(var row in _page.Rows)_grid.Rows.Add(row.Cast<object?>().ToArray());
            } finally {_grid.ResumeLayout();}
            _count.Text=$"Записи: {_page.Total} · показаны {_page.Offset+(_page.Rows.Length==0?0:1)}–{_page.Offset+_page.Rows.Length}";
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {}
          catch(Exception ex){if(!IsDisposed){_page=null;_count.Text="Ошибка чтения: "+ex.Message;}}
        finally{_busy=false;if(!IsDisposed)UpdateButtons();}
    }
    public void RefreshPermissions()=>UpdateButtons();
    private void UpdateButtons() {
        if(IsDisposed)return;
        _refresh.Enabled=!_busy;_previous.Enabled=!_busy&&_offset>0;
        _next.Enabled=!_busy&&_page is not null&&_offset+_page.Rows.Length<_page.Total;
        _choose.Enabled=!_busy&&_canSelect()&&_grid.SelectedRows.Count>0;
    }
    private async Task SelectAsync() {
        if(_busy||!_canSelect()||_page is null||_grid.SelectedRows.Count==0)return;
        int column=Array.IndexOf(_page.Columns,"ProductCode");
        int row=_grid.SelectedRows[0].Index;
        if(column<0||row<0||row>=_page.Rows.Length)return;
        var code=_page.Rows[row][column];if(!string.IsNullOrWhiteSpace(code))await _select(code.Trim());
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;
        _heading.SetBounds(16,12,Math.Max(1,Width-32),45);
        _grid.SetBounds(12,74,Math.Max(1,Width-24),Math.Max(1,Height-172));
        int y=Math.Max(80,Height-86);
        _count.SetBounds(16,y,Math.Max(1,Width-670),56);
        _refresh.SetBounds(Width-644,y,150,56);_previous.SetBounds(Width-488,y,150,56);
        _next.SetBounds(Width-332,y,150,56);_choose.SetBounds(Width-176,y,150,56);
    }
}
