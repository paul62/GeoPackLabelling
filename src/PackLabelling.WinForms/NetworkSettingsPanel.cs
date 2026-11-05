using System.Globalization;
using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class NetworkSettingsPanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop;
    private EquipmentSettingsView? _view;
    private bool _busy,_loaded,_printerLoading;
    private string[] _printerNames=[];
    private bool _disposed;
    private readonly Label _caption=Theme.Label("Номер линии",22);
    private readonly TextBox _line=new(){Font=Theme.Font(26),MaxLength=6};
    private readonly DataGridView _devices=new();
    private readonly Label _message=Theme.Label("Загрузка настроек из локальной БД…",20);
    private readonly Button _save=Theme.Button("Сохранить"),_reload=Theme.Button("Обновить");
    private readonly Button _printers=Theme.Button("Принтеры");
    private readonly Label _printerStatus=Theme.Label("",20);

    public NetworkSettingsPanel(EquipmentClient client,CancellationToken ct) {
        _client=client;_stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Name="SettingsPage";AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;
        _devices.SetBounds(20,104,1140,510);_devices.AllowUserToAddRows=false;_devices.AllowUserToDeleteRows=false;_devices.AllowUserToResizeRows=false;
        _devices.RowHeadersVisible=false;_devices.BackgroundColor=Theme.Widget;_devices.Font=Theme.Font(20);_devices.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        _devices.RowTemplate.Height=56;_devices.ColumnHeadersHeight=52;_devices.MultiSelect=false;_devices.SelectionMode=DataGridViewSelectionMode.CellSelect;
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="device",HeaderText="Устройство",ReadOnly=true,FillWeight=57,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="ip",HeaderText="IP / очередь Windows",MaxInputLength=256,FillWeight=30,SortMode=DataGridViewColumnSortMode.NotSortable});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{Name="port",HeaderText="Порт",MaxInputLength=5,FillWeight=13,SortMode=DataGridViewColumnSortMode.NotSortable});
        _message.SetBounds(20,626,1140,76);_message.TextAlign=ContentAlignment.MiddleLeft;
        
        _save.Click+=async(_,_)=>await SaveAsync();_reload.Click+=async(_,_)=>await LoadAsync();
        _printers.Click+=async(_,_)=>await ReloadPrintersAsync();
        _devices.EditingControlShowing+=(_,e)=>{
            if(e.Control is ComboBox combo) {
                combo.DrawMode=DrawMode.OwnerDrawFixed;combo.ItemHeight=56;combo.MaxDropDownItems=6;
                combo.DropDownWidth=Math.Max(680,combo.Width);combo.DropDownHeight=56*Math.Min(6,Math.Max(1,combo.Items.Count))+4;
                combo.DrawItem-=DrawPrinterItem;combo.DrawItem+=DrawPrinterItem;
            }
        };
        Controls.AddRange([_caption,_line,_devices,_message,_save,_reload,_printers,_printerStatus]);
        UpdateEnabled();
    }
    private void UpdateEnabled() {
        _save.Enabled=!_busy&&_view?.CanSave==true;
        _reload.Enabled=!_busy;_line.ReadOnly=_busy||_view?.CanSave!=true;_devices.ReadOnly=_busy||_view?.CanSave!=true;
        _printers.Enabled=!_busy&&!_printerLoading&&_view?.Values.Devices.Any(d=>d.Kind==NetworkDeviceKind.WindowsPrinter)==true;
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
        UpdatePrinterCells();
    }
    private void UpdatePrinterCells() {
        _devices.EndEdit();
        foreach(DataGridViewRow row in _devices.Rows) {
            if(row.Tag is not DeviceAddress {Kind:NetworkDeviceKind.WindowsPrinter})continue;
            string selected=Convert.ToString(row.Cells[1].Value,CultureInfo.InvariantCulture)??"";
            var cell=new DataGridViewComboBoxCell{DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton,FlatStyle=FlatStyle.Flat,ValueType=typeof(string),MaxDropDownItems=6};
            foreach(string name in new[]{"",selected}.Concat(_printerNames).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))cell.Items.Add(name);
            cell.Value=selected;row.Cells[1]=cell;
        }
    }
    private static void DrawPrinterItem(object? sender,DrawItemEventArgs e) {
        if(sender is not ComboBox combo)return;e.DrawBackground();
        string text=e.Index>=0?Convert.ToString(combo.Items[e.Index],CultureInfo.InvariantCulture)??"":combo.Text;
        TextRenderer.DrawText(e.Graphics,text,combo.Font,new Rectangle(e.Bounds.X+12,e.Bounds.Y,e.Bounds.Width-24,e.Bounds.Height),e.ForeColor,
            TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
    private async Task ReloadPrintersAsync() {
        if(_printerLoading||IsDisposed||_stop.IsCancellationRequested)return;
        _printerLoading=true;UpdateEnabled();_printerStatus.Text="Чтение очередей службы…";_printerStatus.ForeColor=Theme.Ink;
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),_stop.Token);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.WindowsPrinters is null)throw new InvalidDataException(reply.Message);
            _printerNames=reply.WindowsPrinters.Names;UpdatePrinterCells();
            bool missing=_devices.Rows.Cast<DataGridViewRow>().Any(r=>r.Tag is DeviceAddress {Kind:NetworkDeviceKind.WindowsPrinter}&&
                Convert.ToString(r.Cells[1].Value) is {Length:>0} name&&!_printerNames.Contains(name,StringComparer.OrdinalIgnoreCase));
            _printerStatus.Text=missing?"Выбранная очередь отсутствует в списке службы; имя сохранено.":
                $"Очередей: {_printerNames.Length} · {reply.WindowsPrinters.Account}";
            _printerStatus.ForeColor=missing?Color.DarkOrange:Theme.Ink;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
          catch(Exception ex){if(!IsDisposed&&!_stop.IsCancellationRequested){_printerStatus.Text=ex.Message;_printerStatus.ForeColor=Theme.Red;}}
        finally{if(!IsDisposed){_printerLoading=false;UpdateEnabled();}}
    }
    public Task ActivateAsync()=>_loaded?Task.CompletedTask:LoadAsync();
    private async Task LoadAsync() {
        if(_busy)return;_busy=true;UpdateEnabled();_message.Text="Чтение настроек из локальной БД…";
        try {
            var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.GetEquipmentSettings),_stop.Token);
            if(IsDisposed||_stop.IsCancellationRequested)return;
            if(!reply.Accepted||reply.EquipmentSettings is null)throw new InvalidDataException(reply.Message);
            ShowView(reply.EquipmentSettings,reply.Snapshot);
            if(reply.EquipmentSettings.Values.Devices.Any(d=>d.Kind==NetworkDeviceKind.WindowsPrinter))await ReloadPrintersAsync();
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
        _printerStatus.SetBounds(520,16,Math.Max(1,Width-540),56);
        _devices.SetBounds(20,92,Math.Max(1,Width-40),Math.Max(1,Height-240));
        _message.SetBounds(20,Math.Max(100,Height-136),Math.Max(1,Width-40),64);
        _save.SetBounds(Math.Max(20,Width-728),Height-64,228,56);
        _printers.SetBounds(Math.Max(260,Width-488),Height-64,228,56);
        _reload.SetBounds(Math.Max(260,Width-248),Height-64,228,56);
    }
    internal void CheckLayout() {
        PerformLayout();
        foreach(var c in new Control[]{_caption,_line,_devices,_message,_save,_reload,_printers,_printerStatus})
            if(!ClientRectangle.Contains(c.Bounds))throw new InvalidOperationException("Settings page controls are clipped.");
        if(_save.Height<56 || _reload.Height<56)throw new InvalidOperationException("Settings touch targets are too small.");
        foreach(DataGridViewRow row in _devices.Rows) {
            if(row.Tag is DeviceAddress {Kind:NetworkDeviceKind.WindowsPrinter}&&row.Cells[1] is not DataGridViewComboBoxCell)
                throw new InvalidOperationException("Windows printer selection must be a drop-down cell.");
            if(row.Tag is DeviceAddress {Kind:NetworkDeviceKind.Printer or NetworkDeviceKind.Plc}&&row.Cells[1] is DataGridViewComboBoxCell)
                throw new InvalidOperationException("TCP/PLC address must remain an IP field.");
        }
    }
    protected override void Dispose(bool disposing){if(disposing&&!_disposed){_disposed=true;_stop.Cancel();_stop.Dispose();}base.Dispose(disposing);}
}
