using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PlcExchangeForm : Form {
    private sealed record PlcChoice(string? Id, string Name) {
        public override string ToString() => Name;
    }

    private const int DisplayCapacity = 2500;
    private readonly EquipmentClient _client = null!;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private Guid? _session;
    private long _cursor;
    private int _filterVersion;
    private bool _loading;

    public PlcExchangeForm() => InitializeComponent();

    internal PlcExchangeForm(EquipmentClient client, IEnumerable<PlcView> devices) : this() {

        _client = client;
        _device.Items.Add(new PlcChoice(null,"Все ПЛК"));
        foreach (var plc in devices.Where(plc => plc.Role != PlcRole.PalletSide2Line))
            _device.Items.Add(new PlcChoice(plc.Id,$"{DisplayNames.Role(plc.Role)} · {plc.Id}"));
        _device.SelectedIndex = 0;
        _timer.Tick += async (_,_) => await RefreshAsync();
        Shown += async (_,_) => { LayoutTools(); _timer.Start(); await RefreshAsync(); };
        _device.SelectedIndexChanged += async (_,_) => {
            _filterVersion++;
            _cursor = 0;
            _log.Rows.Clear();
            _copy.Enabled = false;
            _packet.Clear();
            await RefreshAsync(force:true);
        };
        _pause.CheckedChanged += async (_,_) => { if (!_pause.Checked) await RefreshAsync(); };
        _log.CurrentCellChanged += (_,_) => _packet.Text = _log.CurrentRow?.Tag is PlcTraceEntry entry ? Format(entry) : "";
        _copy.Click += (_,_) => CopyLog();
        _tools.SizeChanged += (_,_) => LayoutTools();
        LayoutTools();
    }

    private void LayoutTools() {
        const int gap=6,copyWidth=138,pauseWidth=100;
        int right=_tools.ClientSize.Width-3;
        int center=_tools.ClientSize.Height/2;
        _copy.Location=new(right-copyWidth,center-_copy.Height/2);
        _pause.Location=new(_copy.Left-gap-pauseWidth,center-_pause.Height/2);
        _device.SetBounds(3,center-_device.Height/2,Math.Max(1,_pause.Left-3-gap),_device.Height);
    }

    private void CopyLog() {
        string text=string.Join(Environment.NewLine+Environment.NewLine,
            _log.Rows.Cast<DataGridViewRow>().Select(row=>row.Tag).OfType<PlcTraceEntry>().Select(Format));
        if(text.Length==0)return;
        try {Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText,text),true,5,50);}
        catch(System.Runtime.InteropServices.ExternalException) {
            MessageBox.Show(this,"Буфер обмена недоступен. Повторите копирование.","Копирование",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    private async Task RefreshAsync(bool force = false) {
        if (_loading || IsDisposed || (!force && _pause.Checked)) return;
        _loading = true;
        int filterVersion = _filterVersion;
        var ct = _stop.Token;
        try {
            var id = (_device.SelectedItem as PlcChoice)?.Id;
            var reply = await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadPlcTrace,PlcId:id,
                TraceSession:_session,TraceAfter:_cursor),ct);
            if (IsDisposed || filterVersion != _filterVersion) return;
            if (!reply.Accepted || reply.PlcTrace is not {} trace)
                throw new InvalidDataException(string.IsNullOrWhiteSpace(reply.Message)
                    ? "Журнал обмена недоступен. Обновите службу и интерфейс." : reply.Message);
            if (_session != trace.Session) _log.Rows.Clear();
            _session = trace.Session;
            _cursor = trace.Cursor;
            AddEntries(trace.Entries);
            _copy.Enabled = _log.Rows.Count>0;
            _status.Text = ConnectionStatus(reply.Snapshot, id);
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed) _status.Text = ex.Message; }
        finally {
            _loading = false;
            if (!IsDisposed && filterVersion != _filterVersion) await RefreshAsync(force:true);
        }
    }

    private void AddEntries(PlcTraceEntry[] entries) {
        if (entries.Length == 0) return;
        bool follow = _log.Rows.Count == 0 || _log.CurrentRow?.Index == _log.Rows.Count - 1;
        foreach (var entry in entries) {
            int i = _log.Rows.Add(entry.Time.ToLocalTime().ToString("HH:mm:ss.fff"), PlcName(entry),
                Direction(entry), entry.Operation, entry.Detail);
            _log.Rows[i].Tag = entry;
            if (entry.Direction == PlcTraceDirection.Error) _log.Rows[i].DefaultCellStyle.ForeColor = Theme.Red;
        }
        while (_log.Rows.Count > DisplayCapacity) _log.Rows.RemoveAt(0);
        if (follow) _log.CurrentCell = _log.Rows[^1].Cells[0];
    }

    private static string ConnectionStatus(UiSnapshot snapshot, string? id) {
        var plc = id is null
            ? snapshot.Plcs.FirstOrDefault(item => item.Role == PlcRole.RollLine && item.Communication != PlcCommunicationState.Running)
            : snapshot.Plcs.FirstOrDefault(item => item.Id == id);
        if (plc is null) return "";
        return $"{DisplayNames.Role(plc.Role)} · {DeviceAvailabilityText.Plc(plc.Communication)}" +
            (string.IsNullOrWhiteSpace(plc.Error) ? "" : $" · {plc.Error}");
    }

    private static string Direction(PlcTraceEntry entry) =>
        entry.Direction == PlcTraceDirection.Error ? "Ошибка" : entry.Direction.ToString();
    private static string PlcName(PlcTraceEntry entry) => $"{DisplayNames.Role(entry.Role)} · {entry.PlcId}";

    private static string Format(PlcTraceEntry entry) {
        string request = entry.RequestSequence is {} sequence ? $" · Tx #{sequence}" : "";
        string title = $"{entry.Time.ToLocalTime():dd.MM.yyyy HH:mm:ss.fff} · #{entry.Sequence} · {PlcName(entry)} · {Direction(entry)}{request}";
        string hex = entry.Hex is null ? "" : Environment.NewLine + string.Join(" ",
            Enumerable.Range(0,entry.Hex.Length/2).Select(i => entry.Hex.Substring(i*2,2)));
        return title + Environment.NewLine + entry.Operation + " · " + entry.Detail + hex;
    }

    internal async Task CheckAsync() {
        await RefreshAsync();
        if (_log.Rows.Count == 0 || !_packet.Text.Contains("Tx",StringComparison.Ordinal))
            throw new InvalidOperationException("PLC trace did not show its request/response fixture.");
        var roll = _device.Items.Cast<PlcChoice>().First(choice => choice.Id == "roll-line");
        _device.SelectedItem = roll;
        if (_log.Rows.Cast<DataGridViewRow>().Any(row => ((PlcTraceEntry)row.Tag!).PlcId != roll.Id))
            throw new InvalidOperationException("PLC trace filter retained records from another device.");
        Show();
        try {
            foreach(var size in new[]{new Size(760,500),new Size(1100,720)}) {
                ClientSize = size;
                PerformLayout();
                LayoutTools();
                LayoutAudit.Check(Controls[0]);
                LayoutAudit.Check(_tools);
                int Center(Control control)=>control.Top+control.Height/2;
                if(Math.Abs(Center(_pause)-Center(_copy))>1||Math.Abs(Center(_pause)-Center(_device))>1)
                    throw new InvalidOperationException($"The PLC exchange toolbar is not centered: {_device.Bounds} / {_pause.Bounds} / {_copy.Bounds}.");
            }
        } finally {Hide();}
    }

    protected override void Dispose(bool disposing) {
        if (disposing && !IsDisposed) {
            _timer.Dispose();
            _stop.Cancel();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
