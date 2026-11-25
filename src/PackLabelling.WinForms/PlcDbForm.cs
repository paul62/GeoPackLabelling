using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class PlcDbForm : Form {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop=new();
    private readonly System.Windows.Forms.Timer _refresh=new(){Interval=750};
    private readonly ComboBox _plcs=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    private readonly Label _status=Theme.Label("",15);
    private readonly DataGridView _values=new(){
        Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect
    };
    private bool _reading;
    private string? _shownId;
    private (string Block,string Field)[] _fields=[];

    public PlcDbForm(EquipmentClient client,PlcView[] views) {
        _client=client;Text="Данные DB";ClientSize=new(800,700);MinimumSize=new(640,400);
        StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Canvas;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(10),ColumnCount=1,RowCount=3};
        layout.RowStyles.Add(new(SizeType.Absolute,34));layout.RowStyles.Add(new(SizeType.Absolute,32));layout.RowStyles.Add(new(SizeType.Percent,100));
        _plcs.Font=Theme.Font(16);_plcs.DisplayMember=nameof(PlcChoice.Title);_status.Dock=DockStyle.Fill;
        _plcs.Items.AddRange(views.Select(plc=>new PlcChoice(plc.Id,DisplayNames.Role(plc.Role)+" · "+plc.Id)).ToArray());
        foreach(string column in new[]{"Блок","Поле","Значение"})_values.Columns.Add(column,column);
        _values.Font=Theme.Font(14);
        layout.Controls.Add(_plcs,0,0);layout.Controls.Add(_status,0,1);layout.Controls.Add(_values,0,2);Controls.Add(layout);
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
