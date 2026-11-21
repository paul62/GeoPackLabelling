using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
namespace PackLabelling.WinForms;

internal sealed class ArticlesPanel : UserControl {
    private readonly Func<int,int,CancellationToken,Task<ArticleTablePage>> _fetch;
    private readonly CancellationToken _stop;
    private readonly DataGridView _grid=new();
    private readonly Label _heading=Theme.Label("АРТИКУЛЫ",24),_count=Theme.Label("",18),_cellCaption=Theme.Label("ЗНАЧЕНИЕ",18);
    private readonly TextBox _value=new(){ReadOnly=true,Multiline=true,WordWrap=false,ScrollBars=ScrollBars.Both,Font=Theme.Font(18),BackColor=Theme.Card,MaxLength=0};
    private readonly Button _refresh=Theme.Button("ОБНОВИТЬ"),_add=Theme.Button("ДОБАВИТЬ"),_edit=Theme.Button("РЕДАКТИРОВАТЬ"),_chooseBatch=Theme.Button("СМЕНА ПАРТИИ"),_copy=Theme.Button("КОПИРОВАТЬ"),_delete=Theme.Button("УДАЛИТЬ");
    private bool _batchAvailable;
    public event Action? BatchRequested;
    public void ObserveBatchRequest(bool available){_batchAvailable=available;UpdateButtons();}
    private ArticleEditor? _editor;
    private Func<ManualArticleDraft,Task<UiReply>>? _create;
    private EquipmentClient? _client;
    private bool _editing;
    private Func<bool> _administrator=()=>false;
    private bool Administrator=>_administrator();
    private readonly BatchChangePanel? _batch;
    private readonly Dictionary<int,ArticleTablePage> _pages=[];
    private readonly HashSet<int> _pending=[],_failed=[];
    private string[] _columns=[];
    private long _total,_generation;
    private bool _busy;
    private string? _loadError;
    private CancellationTokenSource? _read;
    private const int PageSize=100,MaximumCachedPages=16;
    public ArticlesPanel(EquipmentClient client,CancellationToken stop,BatchChangePanel batch)
        :this(async(offset,size,ct)=> {
            var reply=await client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:offset,PageSize:size),ct);
            return reply.Accepted&&reply.Articles is not null?reply.Articles:throw new InvalidDataException(reply.Message);
        },stop,batch) {
        _create=draft=>client.SendAsync(new(Guid.NewGuid(),CommandKind.CreateManualArticle,ManualArticle:draft),stop);
        _client=client;
        _administrator=()=>client.IsFormTest||WindowsRegistrySettings.IsAdministrator;
        UpdateButtons();
    }
    private ArticlesPanel(Func<int,int,CancellationToken,Task<ArticleTablePage>> fetch,CancellationToken stop,BatchChangePanel? batch=null) {
        _fetch=fetch;_stop=stop;_batch=batch;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;Name="ArticlesPage";
        _grid.Name="AllLocalArticles";_grid.ReadOnly=true;_grid.VirtualMode=true;_grid.AllowUserToAddRows=false;_grid.AllowUserToDeleteRows=false;
        _grid.AllowUserToResizeRows=false;_grid.RowHeadersVisible=false;_grid.MultiSelect=false;_grid.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;_grid.ScrollBars=ScrollBars.Both;_grid.ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText;
        _grid.Font=Theme.Font(16);_grid.RowTemplate.Height=40;_grid.ColumnHeadersHeight=48;_grid.BackgroundColor=Theme.Widget;
        _grid.DefaultCellStyle.NullValue="NULL";_grid.CellValueNeeded+=(_,e)=> {
            var row=Row(e.RowIndex);e.Value=row is not null&&e.ColumnIndex<row.Length?row[e.ColumnIndex]:_loadError is null?"…":"—";
            if(row is null)QueuePage(e.RowIndex);
        };
        _grid.CurrentCellChanged+=(_,_)=>{ShowCell();UpdateButtons();};
        _refresh.Click+=async(_,_)=>await RefreshAsync();
        Controls.AddRange([_heading,_count,_grid,_cellCaption,_value,_refresh,_add,_edit,_chooseBatch,_copy,_delete]);
        _chooseBatch.Visible=batch is not null;_chooseBatch.Click+=(_,_)=>BatchRequested?.Invoke();
        _add.Click+=async(_,_)=>await NewArticleAsync();
        _edit.Click+=async(_,_)=>await EditAsync();
        _copy.Click+=async(_,_)=>await EditAsync(copy:true);
        _delete.Click+=async(_,_)=>await EditAsync(delete:true);
        if(batch is not null){Controls.Add(batch);batch.VisibleChanged+=(_,_)=>PerformLayout();}
        UpdateButtons();
    }
    public async Task RefreshAsync() {
        if(_stop.IsCancellationRequested||IsDisposed)return;
        _read?.Cancel();_read?.Dispose();_read=CancellationTokenSource.CreateLinkedTokenSource(_stop);
        long generation=++_generation;_busy=true;_loadError=null;_pages.Clear();_pending.Clear();_failed.Clear();_columns=[];_grid.RowCount=0;_grid.Columns.Clear();_value.Clear();
        _count.Text="Чтение локальной таблицы…";UpdateButtons();
        try {
            var page=await _fetch(0,PageSize,_read.Token);
            if(IsDisposed||generation!=_generation)return;
            Validate(page,0);_columns=page.Columns;_total=page.Total;
            _grid.SuspendLayout();
            try {
                foreach(var name in _columns)_grid.Columns.Add(new DataGridViewTextBoxColumn{Name=name,HeaderText=name=="ProductEKN"?"EKN":name,Width=name=="ProductEKN"?150:210,Visible=name!="ProductCode"||!_columns.Contains("ProductEKN"),SortMode=DataGridViewColumnSortMode.NotSortable});
                _pages[0]=page;_grid.RowCount=checked((int)_total);
                if(_grid.Columns.Contains("ProductEKN"))_grid.Columns["ProductEKN"]!.DisplayIndex=0;
            } finally {_grid.ResumeLayout();}
            _count.Text=$"Всего строк: {_total:N0} · полей: {_columns.Length}";ShowCell();
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested||generation!=_generation) {}
          catch(Exception ex){if(!IsDisposed&&generation==_generation){_total=0;_grid.RowCount=0;_pages.Clear();_count.Text="Ошибка чтения: "+ex.Message;}}
        finally{if(!IsDisposed&&generation==_generation){_busy=false;UpdateButtons();}}
    }
    private void Validate(ArticleTablePage page,int offset) {
        if(page.Total<0||page.Total>int.MaxValue||page.Offset!=offset||page.Columns.Length==0||page.Columns.Distinct().Count()!=page.Columns.Length||page.Rows.Any(r=>r.Length!=page.Columns.Length))
            throw new InvalidDataException("Служба вернула некорректную таблицу артикулов.");
    }
    private string?[]? Row(int index) {
        if(index<0)return null;
        foreach(var page in _pages.Values)if(index>=page.Offset&&index-page.Offset<page.Rows.Length)return page.Rows[index-page.Offset];
        return null;
    }
    private void QueuePage(int index) {
        if(_busy||_loadError is not null||index<0||index>=_total||_read is null)return;
        int offset=index;if(Row(index) is not null||_failed.Contains(offset)||_pending.Any(start=>index>=start&&index-start<PageSize)||_pending.Count>=2||!_pending.Add(offset))return;
        _=LoadPageAsync(offset,_generation,_read.Token);
    }
    private async Task LoadPageAsync(int offset,long generation,CancellationToken ct) {
        try {
            var page=await _fetch(offset,PageSize,ct);
            if(IsDisposed||generation!=_generation)return;
            Validate(page,offset);
            if(!_columns.SequenceEqual(page.Columns)||page.Total!=_total)throw new InvalidDataException("Таблица изменилась. Нажмите ОБНОВИТЬ для актуального списка.");
            _pages[offset]=page;
            if(_pages.Count>MaximumCachedPages) {
                int current=_grid.FirstDisplayedScrollingRowIndex;
                foreach(int old in _pages.Keys.Where(x=>x!=offset).OrderByDescending(x=>Math.Abs((long)x-current)).Take(_pages.Count-MaximumCachedPages).ToArray())_pages.Remove(old);
            }
            int first=Math.Max(offset,_grid.FirstDisplayedScrollingRowIndex),last=Math.Min(offset+page.Rows.Length,_grid.RowCount);
            if(first>=0)for(int i=first;i<last&&i<first+80;i++)_grid.InvalidateRow(i);
            ShowCell();UpdateButtons();
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) {}
          catch(Exception ex){if(!IsDisposed&&generation==_generation){_failed.Add(offset);_loadError=ex.Message;_count.Text="Ошибка чтения: "+ex.Message;ShowCell();}}
        finally{if(!IsDisposed&&generation==_generation){_pending.Remove(offset);_grid.Invalidate();}}
    }
    private void ShowCell() {
        if(_grid.CurrentCell is not {} cell){_value.Clear();return;}
        var row=Row(cell.RowIndex);
        _cellCaption.Text=$"ЗНАЧЕНИЕ · {_columns.ElementAtOrDefault(cell.ColumnIndex)??""} · строка {cell.RowIndex+1:N0}";
        _value.Text=row is null?_loadError??"Загрузка…":row[cell.ColumnIndex]??"NULL";
        if(row is null)QueuePage(cell.RowIndex);
    }
    public void RefreshPermissions()=>UpdateButtons();
    private async Task NewArticleAsync() {
        if(_client is null||_editor is not null||_editing)return;
        _editing=true;UpdateButtons();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListArticleTemplates),_stop);
            if(!IsDisposed&&reply.Accepted)OpenEditor(templates:reply.ArticleTemplates);
            else if(!IsDisposed)_count.Text=reply.Message;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception ex){if(!IsDisposed)_count.Text=ex.Message;}
        finally{_editing=false;if(!IsDisposed)UpdateButtons();}
    }
    private void OpenEditor(ArticleEditView? source=null,ArticleTemplateChoices? templates=null) {
        if(_editor is not null||_create is null)return;
        _editor=new ArticleEditor(_create,source,copy:source is not null,templates:templates){Bounds=ClientRectangle,Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right|AnchorStyles.Bottom};
        _editor.Saved+=()=>_ = RefreshAsync();
        _editor.Closed+=()=>{var old=_editor;_editor=null;old?.Dispose();};
        Controls.Add(_editor);_editor.BringToFront();
    }
    private string?[]? SelectedRow=>_grid.CurrentCell is {} cell?Row(cell.RowIndex):null;
    private string? Field(string?[] row,string name) {
        int column=Array.IndexOf(_columns,name);
        return column>=0?row[column]:null;
    }
    private string? SelectedCode {
        get {
            if(SelectedRow is not {} row)return null;
            return Field(row,"ProductEKN")??(Field(row,"ProductCode") is {} legacy?ManualArticles.LegacyKeyPrefix+legacy:null);
        }
    }
    private async Task EditAsync(bool delete=false,bool copy=false) {
        if(!Administrator||_client is null||_editor is not null||_editing||SelectedCode is not {} code)return;
        _editing=true;UpdateButtons();
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticleForEdit,ProductCode:code),_stop);
            if(IsDisposed)return;
            if(!reply.Accepted||reply.ArticleEdit is not {} article)throw new InvalidOperationException(reply.Message);
            if(delete) {
                string ekn=article.Fields.GetValueOrDefault("ProductEKN")??"без EKN";
                if(MessageBox.Show(this,"Удалить артикул "+ekn+"? Партии и история печати сохранятся.","Удаление артикула",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                var deleted=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.DeleteLocalArticle,ProductCode:article.ProductCode,
                    ExpectedArticleVersion:article.Version),_stop);
                if(!deleted.Accepted)throw new InvalidOperationException(deleted.Message);
                await RefreshAsync();return;
            }
            if(copy){OpenEditor(article,reply.ArticleTemplates);return;}
            _editor=new ArticleEditor(draft=>_client.SendAsync(new(Guid.NewGuid(),CommandKind.UpdateLocalArticle,ProductCode:article.ProductCode,
                ManualArticle:draft,ExpectedArticleVersion:article.Version),_stop),article,templates:reply.ArticleTemplates){Bounds=ClientRectangle,Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right|AnchorStyles.Bottom};
            _editor.Saved+=()=>_ = RefreshAsync();_editor.Closed+=()=>{var old=_editor;_editor=null;old?.Dispose();UpdateButtons();};
            Controls.Add(_editor);_editor.BringToFront();
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
          catch(Exception ex){if(!IsDisposed)_count.Text=ex.Message;}
        finally{if(!IsDisposed){_editing=false;UpdateButtons();}}
    }
    private void UpdateButtons() {
        if(IsDisposed)return;
        _refresh.Enabled=!_stop.IsCancellationRequested;
        _chooseBatch.Enabled=_batchAvailable&&!_stop.IsCancellationRequested;
        _add.Enabled=_create is not null&&!_editing&&_editor is null&&!_busy&&!_stop.IsCancellationRequested&&_columns.Length>0;
        bool selected=!_busy&&!_editing&&_editor is null&&!_stop.IsCancellationRequested&&SelectedCode is not null;
        _edit.Enabled=_delete.Enabled=Administrator&&selected;
        _copy.Enabled=_create is not null&&selected;
        _edit.AccessibleDescription=Administrator?"Редактирование выбранного локального артикула":"Доступно только администратору компьютера. Запустите программу от имени администратора.";
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_grid is null)return;
        int top=_batch?.Visible==true?BatchChangePanel.PanelHeight+8:0;
        _batch?.SetBounds(12,0,Math.Max(1,Width-24),BatchChangePanel.PanelHeight);
        _heading.SetBounds(16,top+8,Math.Max(1,Width-32),36);
        Button[] buttons=_batch is null?[_edit,_copy,_delete,_add,_refresh]:[_chooseBatch,_edit,_copy,_delete,_add,_refresh];
        int buttonWidth=174,x=Width-16-buttons.Length*buttonWidth-(buttons.Length-1)*8;
        _count.SetBounds(16,top+54,Math.Max(1,x-24),44);
        foreach(var button in buttons){button.SetBounds(x,top+48,buttonWidth,56);x+=buttonWidth+8;}
        int gridTop=top+112,available=Math.Max(1,Height-gridTop-12);
        int valueHeight=Math.Min(136,Math.Max(32,(available-52)/2));
        int gridHeight=Math.Max(1,available-valueHeight-44);
        _grid.SetBounds(12,gridTop,Math.Max(1,Width-24),gridHeight);
        _cellCaption.SetBounds(16,_grid.Bottom+8,Math.Max(1,Width-32),28);
        _value.SetBounds(12,_cellCaption.Bottom+4,Math.Max(1,Width-24),valueHeight);
    }
    internal static async Task CheckVirtualCatalogAsync() {
        string full=new string('Ж',12000)+"\nFULL END";
        string[] columns=["ProductCode",..Enumerable.Range(1,30).Select(i=>"Field"+i),"cached_utc","local_fields"];
        foreach(int returnedRows in new[]{100,17}) {
            var requests=new List<int>();
            using var page=new ArticlesPanel((offset,size,_)=> {
                requests.Add(offset);
                var rows=Enumerable.Range(offset,Math.Min(Math.Min(size,returnedRows),235-offset)).Select(i=>columns.Select((_,col)=>col==0?i.ToString("D8"):col==32?full:col==1?null:"значение "+i).ToArray()).ToArray();
                return Task.FromResult(new ArticleTablePage(235,offset,columns,rows));
            },default);
            page.Size=new(1500,800);page.CreateControl();await page.RefreshAsync();
            if(page.Controls.OfType<Button>().Any(b=>b.Text=="ВЫБРАТЬ"))throw new InvalidOperationException("Catalog still selects a product for manual marking.");
            if(page._grid.RowCount!=235||page._grid.ColumnCount!=33)throw new InvalidOperationException("Article catalog hides rows or fields.");
            await page.LoadPageAsync(200,page._generation,default);
            await page.LoadPageAsync(234,page._generation,default);
            page._grid.CurrentCell=page._grid[32,234];page.ShowCell();
            if(page._value.Text!=full||page.Row(234)?[0]!="00000234"||page.Row(234)?[1] is not null||!requests.Contains(234))
                throw new InvalidOperationException("Full article value, NULL, leading zero or final row was lost.");
        }
        var late=new TaskCompletionSource<ArticleTablePage>(TaskCreationOptions.RunContinuationsAsynchronously);int calls=0;
        using var fresh=new ArticlesPanel((_,_,_)=>++calls==1?late.Task:Task.FromResult(new ArticleTablePage(1,0,["ProductCode"],[["00000001"]])),default);
        fresh.Size=new(1500,800);Task old=fresh.RefreshAsync();await fresh.RefreshAsync();
        late.SetResult(new(2,0,["ProductCode"],[["old-one"],["old-two"]]));await old;
        if(fresh._grid.RowCount!=1||fresh.Row(0)?[0]!="00000001")throw new InvalidOperationException("An obsolete article response replaced a refreshed catalog.");
    }
    internal void CheckLayout() {
        PerformLayout();
        if(_batch?.Visible==true)_batch.CheckLayout();
        var controls=Controls.Cast<Control>().Where(c=>c.Visible&&c!=_editor).ToArray();
        foreach(var control in controls)if(!ClientRectangle.Contains(control.Bounds))throw new InvalidOperationException("Article control clipped: "+control.GetType().Name);
        for(int i=0;i<controls.Length;i++)for(int j=i+1;j<controls.Length;j++)if(controls[i].Bounds.IntersectsWith(controls[j].Bounds))throw new InvalidOperationException("Article controls overlap: "+controls[i].GetType().Name+" / "+controls[j].GetType().Name);
        if(new[]{_edit,_add,_refresh}.Append(_chooseBatch).Where(b=>b.Visible).Any(b=>b.Size!=_refresh.Size))throw new InvalidOperationException("Neighboring article buttons have different sizes.");
    }
    internal async Task CheckEditingAsync() {
        if(_client?.IsFormTest!=true)return;
        await RefreshAsync();_grid.CurrentCell=_grid[0,0];
        var before=(await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),default)).Snapshot;
        var savedPermission=_administrator;
        try {
            _administrator=()=>false;UpdateButtons();await EditAsync();
            if(_edit.Enabled||_editor is not null)throw new InvalidOperationException("An operator can open the article editor.");
            _administrator=()=>true;UpdateButtons();string code=SelectedCode??throw new InvalidOperationException("No selected article.");
            await EditAsync();var editor=_editor??throw new InvalidOperationException("An administrator cannot open the article editor.");
            await editor.CheckEditingAsync(code);await RefreshAsync();
            var read=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticleForEdit,ProductCode:code),default);
            var after=read.Snapshot;
            if(read.ArticleEdit?.Fields.GetValueOrDefault("ProductCategory")!="ПРАВКА АДМИНИСТРАТОРА"||_editor is not null||after.Product!=before.Product||after.Roll!=before.Roll||after.Pallet!=before.Pallet)
                throw new InvalidOperationException("Article editing lost its change or altered active production.");
        } finally{_administrator=savedPermission;UpdateButtons();}
        CheckLayout();
    }
    internal static void CheckCompactBatchLayout(EquipmentClient client,string screenshot) {
        using var batch=new BatchChangePanel(client,default);
        using var page=new ArticlesPanel(client,default,batch){Size=new(1500,580)};
        page.CreateControl();batch.ShowRequest(new("roll-line",UnitKind.Roll,1,"00000001","00000001"));page.CheckLayout();
        batch.CheckConfirmationLayouts(screenshot);
    }
    protected override void Dispose(bool disposing){if(disposing){++_generation;_read?.Cancel();_read?.Dispose();}base.Dispose(disposing);}
}

