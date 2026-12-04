using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class ApplicatorJournalForm : Form {
    private sealed record MarkerChoice(MarkerId? Id, string Text) {
        public override string ToString() => Text;
    }

    private readonly EquipmentClient _client = null!;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private ApplicatorJournalView _journal = new([],[]);
    private bool _loading;

    public ApplicatorJournalForm() => InitializeComponent();

    public ApplicatorJournalForm(EquipmentClient client) : this() {

        _client = client;
        _marker.Items.Add(new MarkerChoice(null,"Все аппликаторы"));
        foreach (var id in Enum.GetValues<MarkerId>()) _marker.Items.Add(new MarkerChoice(id,DisplayNames.Marker(id)));
        _marker.SelectedIndex = 0;
        _marker.SelectedIndexChanged += (_,_) => RenderJournal();

        Shown += async (_,_) => { _timer.Start(); await RefreshAsync(); };
        _timer.Tick += async (_,_) => await RefreshAsync();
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
