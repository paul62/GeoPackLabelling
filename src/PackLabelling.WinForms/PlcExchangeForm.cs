using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class PlcExchangeForm : Form {
    private sealed record PlcChoice(string? Id, string Name) {
        public override string ToString() => Name;
    }

    private const int DisplayCapacity = 2500;
    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private readonly ComboBox _device = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Font(16) };
    private readonly CheckBox _pause = new() { Text = "Пауза", AutoSize = true, Font = Theme.Font(16), Anchor = AnchorStyles.Left };
    private readonly Label _status = Theme.Label("",16);
    private readonly DataGridView _log = new() {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Font = Theme.Font(15), RowTemplate = { Height = 30 },
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
    };
    private readonly TextBox _packet = new() {
        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        Font = new("Consolas", 15, GraphicsUnit.Pixel)
    };
    private Guid? _session;
    private long _cursor;
    private int _filterVersion;
    private bool _loading;

    internal PlcExchangeForm(EquipmentClient client, IEnumerable<PlcView> devices) {
        _client = client;
        Text = "Обмен с ПЛК";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Canvas;
        ClientSize = new(1100,720);
        MinimumSize = new(760,500);
        _device.AccessibleName = "ПЛК";
        _device.Items.Add(new PlcChoice(null,"Все ПЛК"));
        foreach (var plc in devices.Where(plc => plc.Role != PlcRole.PalletSide2Line))
            _device.Items.Add(new PlcChoice(plc.Id,$"{DisplayNames.Role(plc.Role)} · {plc.Id}"));
        _device.SelectedIndex = 0;
        foreach (var (header,weight) in new (string,int)[]{("Время",108),("ПЛК",190),("Tx / Rx",66),("Операция",110),("Данные",350)}) {
            int index = _log.Columns.Add(header,header);
            _log.Columns[index].FillWeight = weight;
            _log.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
        }

        var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        tools.ColumnStyles.Add(new(SizeType.Percent,100));
        tools.ColumnStyles.Add(new(SizeType.Absolute,106));
        tools.ColumnStyles.Add(new(SizeType.Absolute,144));
        var copy = Theme.Button("Копировать");
        copy.Font = Theme.Font(16);
        copy.Dock = DockStyle.Fill;
        tools.Controls.Add(_device,0,0);
        tools.Controls.Add(_pause,1,0);
        tools.Controls.Add(copy,2,0);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        foreach (var (type,height) in new[]{(SizeType.Absolute,42),(SizeType.Percent,100),(SizeType.Absolute,152),(SizeType.Absolute,30)})
            layout.RowStyles.Add(new(type,height));
        _status.Dock = DockStyle.Fill;
        _packet.AccessibleName = "Данные записи обмена";
        layout.Controls.Add(tools,0,0);
        layout.Controls.Add(_log,0,1);
        layout.Controls.Add(_packet,0,2);
        layout.Controls.Add(_status,0,3);
        Controls.Add(layout);

        _timer.Tick += async (_,_) => await RefreshAsync();
        Shown += async (_,_) => { _timer.Start(); await RefreshAsync(); };
        _device.SelectedIndexChanged += async (_,_) => {
            _filterVersion++;
            _cursor = 0;
            _log.Rows.Clear();
            _packet.Clear();
            await RefreshAsync(force:true);
        };
        _pause.CheckedChanged += async (_,_) => { if (!_pause.Checked) await RefreshAsync(); };
        _log.CurrentCellChanged += (_,_) => _packet.Text = _log.CurrentRow?.Tag is PlcTraceEntry entry ? Format(entry) : "";
        copy.Click += (_,_) => {
            if (_log.Rows.Count == 0) return;
            try {
                Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine,
                    _log.Rows.Cast<DataGridViewRow>().Select(row => Format((PlcTraceEntry)row.Tag!))));
            } catch (System.Runtime.InteropServices.ExternalException ex) { _status.Text = ex.Message; }
        };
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
        foreach(var size in new[]{new Size(760,500),new Size(1100,720)}) {
            ClientSize = size;
            PerformLayout();
            LayoutAudit.Check(Controls[0]);
        }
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
