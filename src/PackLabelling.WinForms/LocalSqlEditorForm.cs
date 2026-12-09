using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PackLabelling.Infrastructure;

namespace PackLabelling.WinForms;

internal sealed partial class LocalSqlEditorForm : Form
{
    private SqlConnectionStringBuilder? _settings;
    private CancellationTokenSource? _running;

    public LocalSqlEditorForm()
    {
        InitializeComponent();
        _execute.Click+=async (_,_)=>await ExecuteAsync();
        _cancel.Click+=(_,_)=>_running?.Cancel();
        _query.TextChanged+=(_,_)=>UpdateActions();
        FormClosing+=(_,_)=>_running?.Cancel();
    }

    internal void Connect(string connectionString,string databaseLabel)
    {
        WindowsRegistrySettings.RequireAdministrator();
        _settings=new(connectionString){ConnectTimeout=5,PersistSecurityInfo=false};
        Text=$"Редактор SQL · {databaseLabel} · {_settings.InitialCatalog}";
        UpdateActions();
    }

    private void UpdateActions()
    {
        _execute.Enabled=_settings is not null&&_running is null&&!string.IsNullOrWhiteSpace(_query.Text);
        _cancel.Enabled=_running is not null;
    }

    private async Task ExecuteAsync()
    {
        if(_settings is not {} settings||_running is not null||!WindowsRegistrySettings.IsAdministrator)return;
        string query=_query.Text;
        if(string.IsNullOrWhiteSpace(query))return;

        while(_results.TabCount>0)_results.TabPages[0].Dispose();
        using var cancellation=new CancellationTokenSource();
        _running=cancellation;
        UpdateActions();
        _status.Text="Выполняется…";
        try
        {
            var progress=new Progress<QueryResult>(result=>{
                if(!IsDisposed&&ReferenceEquals(_running,cancellation))
                    AddResult(result.Index,result.Headers,result.Rows);
            });
            var (affected,truncated)=await Task.Run(
                ()=>RunQueryAsync(settings.ConnectionString,query,progress,cancellation.Token),cancellation.Token);
            if(!IsDisposed)
            {
                string rows=affected>=0?$" Изменено строк: {affected}.":"";
                string limit=truncated?" Показана часть результатов.":"";
                _status.Text=$"Выполнено.{rows}{limit}";
            }
        }
        catch(Exception) when(cancellation.IsCancellationRequested)
        {
            if(!IsDisposed)_status.Text="Выполнение отменено.";
        }
        catch(Exception ex)
        {
            if(!IsDisposed)_status.Text=settings.Password.Length==0?ex.Message:
                ex.Message.Replace(settings.Password,"[скрыто]",StringComparison.Ordinal);
        }
        finally
        {
            _running=null;
            if(!IsDisposed)UpdateActions();
        }
    }

    private sealed record QueryResult(int Index,string[] Headers,List<string[]> Rows);

    private static async Task<(int Affected,bool Truncated)> RunQueryAsync(string connectionString,string query,
        IProgress<QueryResult> progress,CancellationToken ct)
    {
        await using var connection=new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command=new SqlCommand(query,connection){CommandTimeout=60};
        await using var reader=await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
        int resultSets=0,cellsLeft=20_000;
        bool truncated=false;
        do
        {
            if(reader.FieldCount==0)continue;
            resultSets++;
            if(cellsLeft<reader.FieldCount||resultSets>12){truncated=true;continue;}
            int rowLimit=Math.Min(1000,cellsLeft/reader.FieldCount);
            var headers=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
            var rows=new List<string[]>();
            while(await reader.ReadAsync(ct))
            {
                if(rows.Count==rowLimit){truncated=true;break;}
                var row=new string[headers.Length];
                for(int i=0;i<row.Length;i++)
                {
                    ct.ThrowIfCancellationRequested();
                    row[i]=ReadCell(reader,i,types[i]);
                }
                rows.Add(row);
            }
            cellsLeft-=headers.Length*Math.Max(1,rows.Count);
            progress.Report(new(resultSets,headers,rows));
        } while(await reader.NextResultAsync(ct));
        return (reader.RecordsAffected,truncated);
    }

    private static string ReadCell(SqlDataReader reader,int ordinal,string type)
    {
        if(reader.IsDBNull(ordinal))return "NULL";
        if(type is "binary" or "varbinary" or "image" or "timestamp" or "rowversion")
        {
            var bytes=new byte[128];
            int length=(int)reader.GetBytes(ordinal,0,bytes,0,bytes.Length);
            return "0x"+Convert.ToHexString(bytes.AsSpan(0,length))+(length==bytes.Length?"…":"");
        }
        if(type is "char" or "varchar" or "text" or "nchar" or "nvarchar" or "ntext")
        {
            using var field=reader.GetTextReader(ordinal);
            var buffer=new char[513];
            int length=field.ReadBlock(buffer,0,buffer.Length);
            return new string(buffer,0,Math.Min(length,512))+(length>512?"…":"");
        }
        object value=reader.GetValue(ordinal);
        return value is string {Length:>512} text?text[..512]+"…":
            Convert.ToString(value,CultureInfo.CurrentCulture)??"";
    }

    private void AddResult(int index,string[] headers,List<string[]> rows)
    {
        var grid=new DataGridView
        {
            Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            RowHeadersVisible=false,VirtualMode=true,BackgroundColor=Color.White
        };
        for(int i=0;i<headers.Length;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText=headers[i].Length==0?$"({i+1})":headers[i],SortMode=DataGridViewColumnSortMode.NotSortable,Width=150
            });
        grid.CellValueNeeded+=(_,e)=>e.Value=rows[e.RowIndex][e.ColumnIndex];
        grid.RowCount=rows.Count;
        var tab=new TabPage($"Результат {index} ({rows.Count})");
        tab.Controls.Add(grid);
        _results.TabPages.Add(tab);
    }
}
