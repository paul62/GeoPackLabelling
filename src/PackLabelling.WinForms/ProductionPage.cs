namespace PackLabelling.WinForms;

internal sealed partial class ProductionPage : UserControl
{
    public ProductionPage() => InitializeComponent();

    internal DataGridView HistoryGrid => _historyGrid;
    internal RoundedButton PreviousProducts => _previousProducts;
    internal RoundedButton NextProducts => _nextProducts;
    internal BatchesPanel Batches => _batches;
    internal Label HistoryHeading => _historyHeading;
    internal Label RollCount => _rollCount;
    internal RoundedButton HistoryOpen => _historyOpen;
}
