using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class LocalBatchForm : Form
{

    public LocalBatchForm() => InitializeComponent();

    internal LocalBatchForm(ProductData product) : this()
    {
        _article.Text = $"EKN {product.Code} · {product.Name}";
        _batch.Text = product.Batch;
        var date = product.BatchDate.ToDateTime(TimeOnly.MinValue);
        if (date >= _batchDate.MinDate && date <= _batchDate.MaxDate)
            _batchDate.Value = date;
    }

    internal string BatchNumber => _batch.Text.Trim();
    internal DateOnly BatchDate => DateOnly.FromDateTime(_batchDate.Value);
}
