using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PlcDbForm : Form {
    private readonly EquipmentClient _client = null!;
    private readonly CancellationTokenSource _stop=new();
    private readonly System.Windows.Forms.Timer _refresh=new(){Interval=750};
    private bool _reading;
    private string? _shownId;
    private (string Block,string Field)[] _fields=[];

    public PlcDbForm() => InitializeComponent();

    public PlcDbForm(EquipmentClient client,PlcView[] views) : this() {

        _client=client;
        _plcs.Items.AddRange(views.Select(plc=>new PlcChoice(plc.Id,DisplayNames.Role(plc.Role)+" · "+plc.Id)).ToArray());
        _plcs.SelectedIndexChanged+=async(_,_)=>{_values.Rows.Clear();_fields=[];_status.Text="";await ReadAsync();};
        _refresh.Tick+=async(_,_)=>await ReadAsync();
        Shown+=(_,_)=>{if(_plcs.Items.Count>0)_plcs.SelectedIndex=0;_refresh.Start();};
    }
    private sealed record PlcChoice(string Id,string Title);

    private async Task ReadAsync() {
        if(_reading||_stop.IsCancellationRequested||_plcs.SelectedItem is not PlcChoice selected)return;
        _reading=true;
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadPlcDb,PlcId:selected.Id),_stop.Token);
            if(IsDisposed||!Equals(selected,_plcs.SelectedItem))return;
            bool online=reply.Snapshot.Plcs.FirstOrDefault(p=>p.Id==selected.Id)?.CanCommand==true;
            if(reply.PlcDb is not {} snapshot){_status.Text=reply.Message;return;}
            _status.Text=(online?"НА СВЯЗИ":"НЕТ СВЯЗИ")+" · "+snapshot.ReadUtc.ToLocalTime().ToString("HH:mm:ss.fff");
            _status.ForeColor=online?Theme.Green:Theme.Red;
            var values=snapshot.Blocks.SelectMany(b=>b.Value.Select(f=>(Block:b.Key,Field:f.Key,Value:f.Value))).ToArray();
            var fields=values.Select(v=>(v.Block,v.Field)).ToArray();
            if(_shownId!=selected.Id||!_fields.SequenceEqual(fields)) {
                _shownId=selected.Id;_fields=fields;_values.Rows.Clear();
                foreach(var value in values)_values.Rows.Add(value.Block,value.Field,value.Value);
            } else {
                for(int i=0;i<values.Length;i++)_values.Rows[i].Cells[2].Value=values[i].Value;
            }
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
          catch(Exception){if(!IsDisposed){_status.Text="НЕТ СВЯЗИ";_status.ForeColor=Theme.Red;}}
        finally{_reading=false;}
    }
    protected override void Dispose(bool disposing){
        if(disposing){_refresh.Dispose();_stop.Cancel();_stop.Dispose();}
        base.Dispose(disposing);
    }
}
