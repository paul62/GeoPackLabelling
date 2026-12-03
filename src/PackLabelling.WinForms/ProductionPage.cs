namespace PackLabelling.WinForms;

internal sealed partial class ProductionPage : UserControl
{
    public ProductionPage() => InitializeComponent();

    internal DataGridView HistoryGrid => _historyGrid;
    internal RoundedButton BatchView => _batchView;
    internal BatchesPanel Batches => _batches;
    internal Label HistoryHeading => _historyHeading;
    internal RoundedButton HistoryOpen => _historyOpen;
}
