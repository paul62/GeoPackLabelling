namespace PackLabelling.WinForms;

internal sealed partial class LayoutsPage
{
    private TableLayoutPanel _layout = null!;
    private FlowLayoutPanel _toolbar = null!;
    private ComboBox _articles = null!;
    private Label _status = null!;
    private TableLayoutPanel _pair = null!;
    private LayoutBindingsCard _roll = null!;
    private LayoutBindingsCard _pallet = null!;

    private void InitializeComponent()
    {
        _layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        _toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _articles = new ComboBox { Name = "layoutArticle", DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.ActionFont, Width = 540 };
        var ekn = Theme.Label("EKN", 16);
        ekn.Size = new Size(52, 30);
        _toolbar.Controls.Add(ekn);
        _toolbar.Controls.Add(_articles);
        _pair = new TableLayoutPanel { Name = "layoutPair", Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        _pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _roll = new LayoutBindingsCard { Name = "rollBindings", Dock = DockStyle.Fill };
        _pallet = new LayoutBindingsCard { Name = "palletBindings", Dock = DockStyle.Fill };
        _status = Theme.Label("", 15);
        _status.Dock = DockStyle.Fill;
        _pair.Controls.Add(_roll, 0, 0);
        _pair.Controls.Add(_pallet, 1, 0);
        _layout.Controls.Add(_toolbar, 0, 0);
        _layout.Controls.Add(_pair, 0, 1);
        _layout.Controls.Add(_status, 0, 2);
        Controls.Add(_layout);
    }
}
