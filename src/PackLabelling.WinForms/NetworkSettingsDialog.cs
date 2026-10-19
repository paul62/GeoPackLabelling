using System.Globalization;
using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class NetworkSettingsDialog : Form {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop;
    private EquipmentSettingsView? _view;
    private bool _busy;
    private bool _disposed;
    private readonly TextBox _line=new(){Font=Theme.Font(26),MaxLength=6};
    private readonly DataGridView _devices=new();
    private readonly Label _message=Theme.Label("Загрузка настроек из локальной БД…",20);
    private readonly Button _save=Theme.Button("Сохранить"),_reload=Theme.Button("Обновить"),_close=Theme.Button("Закрыть");

    public NetworkSettingsDialog(EquipmentClient client,CancellationToken ct) {
        _client=client;_stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Text="Настройки линии и устройств";StartPosition=FormStartPosition.CenterParent;ClientSize=new(1180,800);
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;BackColor=Theme.Canvas;
        var caption=Theme.Label("Номер линии",22);caption.SetBounds(20,22,240,52);_line.SetBounds(272,22,220,52);
        _devices.SetBounds(20,104,1140,510);_devices.AllowUserToAddRows=false;_devices.AllowUserToDeleteRows=false;_devices.AllowUserToResizeRows=false;
        _devices.RowHeadersVisible=false;_devices.BackgroundColor=Theme.Widget;_devices.Font=Theme.Font(20);_devices.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        _devices.RowTemplate.Height=56;_devices.ColumnHeadersHeight=52;_devices.MultiSelect=false;_devices.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="device",HeaderText="Устройство",ReadOnly=true,FillWeight=57,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="ip",HeaderText="IP-адрес",MaxInputLength=64,FillWeight=30,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="port",HeaderText="Порт",MaxInputLength=5,FillWeight=13,SortMode=DataGridViewColumnSortMode.NotSortable});
        _message.SetBounds(20,626,1140,76);_message.TextAlign=ContentAlignment.MiddleLeft;
        _save.SetBounds(452,724,228,56);_reload.SetBounds(692,724,228,56);_close.SetBounds(932,724,228,56);_close.DialogResult=DialogResult.Cancel;
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        Shown+=async(_,_)=>await LoadAsync();FormClosed+=(_,_)=>_stop.Cancel();
        Controls.AddRange([caption,_line,_devices,_message,_save,_reload,_close]);CancelButton=_close;
        UpdateEnabled();
    }
    private void UpdateEnabled() {
        _save.Enabled=!_busy&&_view?.CanSave==true;
        _reload.Enabled=!_busy;_line.ReadOnly=_busy||_view?.CanSave!=true;_devices.ReadOnly=_busy||_view?.CanSave!=true;
    }
    private void ShowView(EquipmentSettingsView view,UiSnapshot snapshot) {
        _view=view;_line.Text=view.Values.LineNumber>0?view.Values.LineNumber.ToString(CultureInfo.InvariantCulture):"";
        _devices.Rows.Clear();
        foreach(var device in view.Values.Devices) {
            string name=device.Kind==NetworkDeviceKind.Plc?snapshot.Plcs.FirstOrDefault(p=>p.Id==device.Id)?.Role switch {
                PlcRole.RollLine=>"ПЛК упаковки",PlcRole.PalletLine=>"ПЛК паллетайзера",PlcRole.RollApplicator=>"ПЛК аппликатора рулона",
                PlcRole.PalletSide1Applicator=>"ПЛК аппликатора поддона 1",PlcRole.PalletSide2Applicator=>"ПЛК аппликатора поддона 2",_=>device.Id
            }:device.Id switch{"Roll"=>"Принтер рулона","PalletSide1"=>"Принтер поддона 1","PalletSide2"=>"Принтер поддона 2",_=>device.Id};
            int row=_devices.Rows.Add(name,device.IpAddress,device.Port);_devices.Rows[row].Tag=device;
        }
        _message.Text=view.Message??"Номер линии и адреса хранятся в локальной БД. После сохранения перезапустите службу оборудования.";
        _message.ForeColor=view.CanSave&&!view.RestartRequired?Theme.Ink:Color.DarkOrange;
    }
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
                if(!int.TryParse(Convert.ToString(row.Cells[2].Value,CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out int port))
                    throw new InvalidDataException("Укажите числовой порт для устройства: "+row.Cells[0].Value);
                devices.Add(original with{IpAddress=Convert.ToString(row.Cells[1].Value,CultureInfo.InvariantCulture)??"",Port=port});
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
    protected override void Dispose(bool disposing){if(disposing&&!_disposed){_disposed=true;_stop.Cancel();_stop.Dispose();}base.Dispose(disposing);}
}
