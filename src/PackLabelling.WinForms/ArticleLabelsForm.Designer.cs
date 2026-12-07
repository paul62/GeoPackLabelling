#nullable disable

namespace PackLabelling.WinForms;

partial class ArticleLabelsForm {
    private TableLayoutPanel _layout;
    private Label _rollTitle;
    private Label _palletTitle;
    private LabelPreview _roll;
    private LabelPreview _pallet;
    private RoundedButton _printRoll;
    private RoundedButton _printPallet;

    private void InitializeComponent() {
        _layout=new TableLayoutPanel();
        _rollTitle=new Label();
        _palletTitle=new Label();
        _roll=new LabelPreview();
        _pallet=new LabelPreview();
        _printRoll=new RoundedButton();
        _printPallet=new RoundedButton();
        SuspendLayout();
        _layout.SuspendLayout();
        ClientSize=new Size(1240,670);
        MinimumSize=new Size(900,480);
        AutoScaleMode=AutoScaleMode.None;
        BackColor=Color.FromArgb(241,244,248);
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        _layout.Dock=DockStyle.Fill;
        _layout.Padding=new Padding(8);
        _layout.ColumnCount=2;
        _layout.RowCount=3;
        _layout.ColumnStyles.Add(new(SizeType.Percent,50F));
        _layout.ColumnStyles.Add(new(SizeType.Percent,50F));
        _layout.RowStyles.Add(new(SizeType.Absolute,42F));
        _layout.RowStyles.Add(new(SizeType.Percent,100F));
        _layout.RowStyles.Add(new(SizeType.Absolute,56F));
        _rollTitle.Text="РУЛОН";
        _palletTitle.Text="ПОДДОН";
        _rollTitle.TextAlign=_palletTitle.TextAlign=ContentAlignment.MiddleCenter;
        _rollTitle.Font=_palletTitle.Font=new Font("Segoe UI",22F,FontStyle.Regular,GraphicsUnit.Pixel);
        _rollTitle.Dock=_palletTitle.Dock=_roll.Dock=_pallet.Dock=DockStyle.Fill;
        _roll.AutoRotateToFit=_pallet.AutoRotateToFit=true;
        _printRoll.Text=_printPallet.Text="Печать";
        _printRoll.Dock=_printPallet.Dock=DockStyle.Fill;
        _printRoll.Font=_printPallet.Font=new Font("Segoe UI",18F,FontStyle.Regular,GraphicsUnit.Pixel);
        _printRoll.BackColor=_printPallet.BackColor=Color.FromArgb(32,92,164);
        _printRoll.ForeColor=_printPallet.ForeColor=Color.White;
        _printRoll.Enabled=_printPallet.Enabled=false;
        _layout.Controls.Add(_rollTitle,0,0);
        _layout.Controls.Add(_palletTitle,1,0);
        _layout.Controls.Add(_roll,0,1);
        _layout.Controls.Add(_pallet,1,1);
        _layout.Controls.Add(_printRoll,0,2);
        _layout.Controls.Add(_printPallet,1,2);
        Controls.Add(_layout);
        _layout.ResumeLayout(false);
        ResumeLayout(false);
    }
}
