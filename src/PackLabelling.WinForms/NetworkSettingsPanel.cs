using System.Globalization;
using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class NetworkSettingsPanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop;
    private EquipmentSettingsView? _view;
    private bool _busy,_loaded;
    private bool _disposed;
    private readonly Label _caption=Theme.Label("Номер линии",22);
    private readonly TextBox _line=new(){Font=Theme.Font(26),MaxLength=6};
    private readonly DataGridView _devices=new();
    private readonly Label _message=Theme.Label("Загрузка настроек из локальной БД…",20);
    private readonly Button _save=Theme.Button("Сохранить"),_reload=Theme.Button("Обновить");

    public NetworkSettingsPanel(EquipmentClient client,CancellationToken ct) {
        _client=client;_stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Name="SettingsPage";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        _devices.SetBounds(20,104,1140,510);_devices.AllowUserToAddRows=false;_devices.AllowUserToDeleteRows=false;_devices.AllowUserToResizeRows=false;
        _devices.RowHeadersVisible=false;_devices.BackgroundColor=Theme.Widget;_devices.Font=Theme.Font(20);_devices.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        _devices.RowTemplate.Height=56;_devices.ColumnHeadersHeight=52;_devices.MultiSelect=false;_devices.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="device",HeaderText="Устройство",ReadOnly=true,FillWeight=57,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="ip",HeaderText="IP / очередь Windows",MaxInputLength=64,FillWeight=30,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="port",HeaderText="Порт",MaxInputLength=5,FillWeight=13,SortMode=DataGridViewColumnSortMode.NotSortable});
        _message.SetBounds(20,626,1140,76);_message.TextAlign=ContentAlignment.MiddleLeft;
        
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        Controls.AddRange([_caption,_line,_devices,_message,_save,_reload]);
        UpdateEnabled();
    }
    private void UpdateEnabled() {
        _save.Enabled=!_busy&&_view?.CanSave==true;
        _reload.Enabled=!_busy;_line.ReadOnly=_busy||_view?.CanSave!=true;_devices.ReadOnly=_busy||_view?.CanSave!=true;
    }
    private void ShowView(EquipmentSettingsView view,UiSnapshot snapshot) {
        _loaded=true;_view=view;_line.Text=view.Values.LineNumber>0?view.Values.LineNumber.ToString(CultureInfo.InvariantCulture):"";
        _devices.Rows.Clear();
        foreach(var device in view.Values.Devices) {
            string name=device.Kind==NetworkDeviceKind.Plc?snapshot.Plcs.FirstOrDefault(p=>p.Id==device.Id)?.Role switch {
                PlcRole.RollLine=>"ПЛК упаковки",PlcRole.PalletLine=>"ПЛК паллетайзера",PlcRole.RollApplicator=>"ПЛК аппликатора рулона",
                PlcRole.PalletSide1Applicator=>"ПЛК аппликатора поддона 1",PlcRole.PalletSide2Applicator=>"ПЛК аппликатора поддона 2",_=>device.Id
            }:device.Id switch{"Roll"=>"Принтер рулона","PalletSide1"=>"Принтер поддона 1","PalletSide2"=>"Принтер поддона 2",_=>device.Id};
            int row=_devices.Rows.Add(name,device.IpAddress,device.Kind==NetworkDeviceKind.WindowsPrinter?"":device.Port);
            _devices.Rows[row].Tag=device;
            if(device.Kind==NetworkDeviceKind.WindowsPrinter)_devices.Rows[row].Cells[2].ReadOnly=true;
        }
        _message.Text=view.Message??"Номер линии и адреса хранятся в локальной БД. После сохранения перезапустите службу оборудования.";
        _message.ForeColor=view.CanSave&&!view.RestartRequired?Theme.Ink:Color.DarkOrange;
    }
    public Task ActivateAsync()=>_loaded?Task.CompletedTask:LoadAsync();
    private async Task LoadAsync() {
        if(_busy)return;_busy=true;UpdateEnabled();_message.Text="Чтение настроек из локальной БД…";
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.GetEquipmentSettings),_stop.Token);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.EquipmentSettings is null)throw new InvalidDataException(reply.Message);
            ShowView(reply.EquipmentSettings,reply.Snapshot);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
          catch(Exception ex){if(!IsDisposed&&!_stop.IsCancellationRequested){_view=null;_message.Text=ex.Message;_message.ForeColor=Theme.Red;}}
        finally{if(!IsDisposed){_busy=false;UpdateEnabled();}}
    }
    private async Task SaveAsync() {
        var view=_view;if(_busy||view?.CanSave!=true)return;
        try {
            _devices.EndEdit();
            if(!int.TryParse(_line.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number is <1 or >999999)
                throw new InvalidDataException("Укажите номер линии от 1 до 999999.");
            var devices=new List<DeviceAddress>();
            foreach(DataGridViewRow row in _devices.Rows) {
                var original=(DeviceAddress)row.Tag!;
                if(!int.TryParse(Convert.ToString(row.Cells[2].Value,CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out int port)
                    && original.Kind!=NetworkDeviceKind.WindowsPrinter)
                    throw new InvalidDataException("Укажите числовой порт для устройства: "+row.Cells[0].Value);
                devices.Add(original with{IpAddress=Convert.ToString(row.Cells[1].Value,CultureInfo.InvariantCulture)??"",Port=original.Kind==NetworkDeviceKind.WindowsPrinter?0:port});
            }
            _busy=true;UpdateEnabled();_message.Text="Сохранение настроек в локальной БД…";
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.SaveEquipmentSettings,EquipmentSettings:new(number,devices.ToArray()),ExpectedSettingsRevision:view.Revision),_stop.Token);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.EquipmentSettings is null)throw new InvalidDataException(reply.Message);
            ShowView(reply.EquipmentSettings,reply.Snapshot);
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
          catch(Exception ex){if(!IsDisposed&&!_stop.IsCancellationRequested){_message.Text=ex.Message;_message.ForeColor=Theme.Red;}}
        finally{if(!IsDisposed){_busy=false;UpdateEnabled();}}
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_devices is null)return;
        _caption.SetBounds(20,16,240,56);_line.SetBounds(272,18,220,52);
        _devices.SetBounds(20,92,Math.Max(1,Width-40),Math.Max(1,Height-240));
        _message.SetBounds(20,Math.Max(100,Height-136),Math.Max(1,Width-40),64);
        _save.SetBounds(Math.Max(20,Width-488),Height-64,228,56);
        _reload.SetBounds(Math.Max(260,Width-248),Height-64,228,56);
    }
    internal void CheckLayout() {
        PerformLayout();
        foreach(var c in new Control[]{_caption,_line,_devices,_message,_save,_reload})
            if(!ClientRectangle.Contains(c.Bounds))throw new InvalidOperationException("Settings page controls are clipped.");
        if(_save.Height<56 || _reload.Height<56)throw new InvalidOperationException("Settings touch targets are too small.");
    }
    protected override void Dispose(bool disposing){if(disposing&&!_disposed){_disposed=true;_stop.Cancel();_stop.Dispose();}base.Dispose(disposing);}
}

