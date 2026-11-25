using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed class ApplicatorJournalForm : Form {
    private sealed record MarkerChoice(MarkerId? Id, string Text) {
        public override string ToString() => Text;
    }

    private readonly EquipmentClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly ComboBox _marker = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Font(16) };
    private readonly Label _status = Theme.Label("",15);
    private readonly DataGridView _alarms = NewGrid(), _work = NewGrid();
    private ApplicatorJournalView _journal = new([],[]);
    private bool _loading;

    public ApplicatorJournalForm(EquipmentClient client) {
        _client = client;
        Text = "Журналы аппликаторов";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Canvas;
        ClientSize = new(980,580);
        MinimumSize = new(700,390);

        _marker.AccessibleName = "Аппликатор";
        _marker.Items.Add(new MarkerChoice(null,"Все аппликаторы"));
        foreach (var id in Enum.GetValues<MarkerId>()) _marker.Items.Add(new MarkerChoice(id,DisplayNames.Marker(id)));
        _marker.SelectedIndex = 0;
        _marker.SelectedIndexChanged += (_,_) => RenderJournal();

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = Theme.ActionFont };
        var alarms = new TabPage("Журнал аварий");
        var work = new TabPage("Журнал работы");
        alarms.Controls.Add(_alarms);
        work.Controls.Add(_work);
        tabs.TabPages.AddRange([alarms,work]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Absolute,36));
        layout.RowStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.Absolute,28));
        _status.Dock = DockStyle.Fill;
        _status.ForeColor = Theme.Red;
        layout.Controls.Add(_marker,0,0);
        layout.Controls.Add(tabs,0,1);
        layout.Controls.Add(_status,0,2);
        Controls.Add(layout);

        Shown += async (_,_) => { _timer.Start(); await RefreshAsync(); };
        _timer.Tick += async (_,_) => await RefreshAsync();
    }

    private static DataGridView NewGrid() {
        var grid = new DataGridView {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Font = Theme.Font(15), RowTemplate = { Height = 28 },
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        foreach (var (name,weight) in new[]{("Время",120),("Аппликатор",135),("Событие",110),("Подробности",300)}) {
            int column = grid.Columns.Add(name,name);
            grid.Columns[column].FillWeight = weight;
            grid.Columns[column].SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        return grid;
    }

    private async Task RefreshAsync() {
        if (_loading || IsDisposed) return;
        _loading = true;
        var token = _stop.Token;
        try {
            var reply = await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadApplicatorJournal),token);
            if (IsDisposed || token.IsCancellationRequested) return;
            if (!reply.Accepted || reply.ApplicatorJournal is not {} journal)
                throw new InvalidDataException(string.IsNullOrWhiteSpace(reply.Message)?"Журналы недоступны":reply.Message);
            if (!_journal.Alarms.SequenceEqual(journal.Alarms) || !_journal.Work.SequenceEqual(journal.Work)) {
                _journal = journal;
                RenderJournal();
            }
            _status.Text = "";
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
        } catch (Exception error) {
            if (!IsDisposed && !token.IsCancellationRequested) _status.Text = error.Message;
        } finally { _loading = false; }
    }

    private void RenderJournal() {
        var id = (_marker.SelectedItem as MarkerChoice)?.Id;
        RenderGrid(_alarms,_journal.Alarms,id);
        RenderGrid(_work,_journal.Work,id);
    }

    private static void RenderGrid(DataGridView grid, ApplicatorJournalEntry[] entries, MarkerId? id) {
        var selected = grid.CurrentRow?.Tag as ApplicatorJournalEntry;
        var top = grid.Visible && grid.IsHandleCreated && grid.FirstDisplayedScrollingRowIndex > 0
            ? grid.Rows[grid.FirstDisplayedScrollingRowIndex].Tag as ApplicatorJournalEntry : null;
        grid.Rows.Clear();
        foreach (var entry in entries) {
            if (id.HasValue && entry.Marker != id.Value) continue;
            int index = grid.Rows.Add(entry.Time.ToLocalTime().ToString("dd.MM HH:mm:ss.fff"),DisplayNames.Marker(entry.Marker),
                entry.Event,entry.Message);
            grid.Rows[index].Tag = entry;
            grid.Rows[index].Cells[3].ToolTipText = entry.Message;
            if (entry == selected) grid.CurrentCell = grid.Rows[index].Cells[0];
        }
        if (top is not null && grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => Equals(row.Tag,top)) is {} prior)
            grid.FirstDisplayedScrollingRowIndex = prior.Index;
    }

    internal async Task CheckAsync() {
        await RefreshAsync();
        if (_alarms.Rows.Count == 0 || _work.Rows.Count < 2)
            throw new InvalidOperationException("Applicator journals did not load.");
        _marker.SelectedIndex = 1;
        if (_work.Rows.Count != 1 || _work.Rows[0].Tag is not ApplicatorJournalEntry { Marker: MarkerId.Roll })
            throw new InvalidOperationException("Applicator journal filter did not select the roll applicator.");
    }

    protected override void Dispose(bool disposing) {
        if (disposing && !_stop.IsCancellationRequested) {
            _timer.Dispose();
            _stop.Cancel();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
