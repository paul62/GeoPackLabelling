namespace PackLabelling.WinForms;

internal sealed partial class LayoutBindingsCard
{
    private TableLayoutPanel _layout = null!;
    private TableLayoutPanel _header = null!;
    private Label _title = null!;
    private TableLayoutPanel _formats = null!;
    private TableLayoutPanel _qrOptions = null!;
    private ComboBox _media = null!;
    private NumericUpDown _blow = null!;
    private ComboBox _qrLevel = null!;
    private NumericUpDown _qrMargin = null!;
    private CheckBox _erpQr = null!;
    private RoundedButton _samples = null!;
    private RoundedButton _fonts = null!;
    private RoundedButton _rotate = null!;
    private RoundedButton _print = null!;
    private MxlBindingCanvas _preview = null!;
    private DataGridView _bindings = null!;
    private FlowLayoutPanel _actions = null!;
    private RoundedButton _editFields = null!;
    private RoundedButton _save = null!;
    private Label _warning = null!;

    private void InitializeComponent()
    {
        BackColor=Theme.Card;
        _layout=new TableLayoutPanel { Name="layoutRows", Dock=DockStyle.Fill, RowCount=7, ColumnCount=1, Padding=new Padding(8) };
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent,43));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent,57));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute,30));
        _header=new TableLayoutPanel { Name="layoutHeader", Dock=DockStyle.Fill, ColumnCount=3, RowCount=1 };
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,126));
        _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,126));
        _header.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        _title=Theme.Label("",17,true);
        _title.Dock=DockStyle.Fill;
        _print=Theme.Button("Печать");
        _print.Dock=DockStyle.Fill;
        _header.Controls.Add(_title,0,0);
        _rotate=Theme.Button("Повернуть");
        _rotate.AccessibleName="Повернуть предпросмотр";
        _rotate.Dock=DockStyle.Fill;
        _header.Controls.Add(_rotate,1,0);
        _header.Controls.Add(_print,2,0);
        _preview=new MxlBindingCanvas { Dock=DockStyle.Fill };
        _bindings=new DataGridView {
            Name="templateBindings", Dock=DockStyle.Fill, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,RowHeadersVisible=false,
            MultiSelect=false,EditMode=DataGridViewEditMode.EditOnEnter,Font=Theme.Font(15)
        };
        _bindings.RowTemplate.Height=32;
        _bindings.Columns.Add(new DataGridViewTextBoxColumn { HeaderText="Поле макета",ReadOnly=true,FillWeight=32 });
        _bindings.Columns.Add(new DataGridViewComboBoxColumn { HeaderText="Источник",FillWeight=36,FlatStyle=FlatStyle.Flat });
        _bindings.Columns.Add(new DataGridViewTextBoxColumn { HeaderText="Значение",ReadOnly=true,FillWeight=32 });
        _formats=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=4, RowCount=1, Margin=Padding.Empty };
        _formats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,86));
        _formats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _formats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,108));
        _formats.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,72));
        _media=new ComboBox { Dock=DockStyle.Fill, DropDownStyle=ComboBoxStyle.DropDownList, Font=Theme.Font(15), IntegralHeight=false };
        _blow=new NumericUpDown { Dock=DockStyle.Fill, Maximum=10000, Increment=100, Font=Theme.Font(15) };
        _formats.Controls.Add(Theme.Label("Носитель",15),0,0);
        _formats.Controls.Add(_media,1,0);
        _formats.Controls.Add(Theme.Label("Поддув, мс",15),2,0);
        _formats.Controls.Add(_blow,3,0);
        _qrOptions=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=5, RowCount=1, Margin=Padding.Empty };
        _qrOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,134));
        _qrOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,56));
        _qrOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,132));
        _qrOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,56));
        _qrOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        _qrLevel=new ComboBox { Dock=DockStyle.Fill, DropDownStyle=ComboBoxStyle.DropDownList, Font=Theme.Font(15) };
        _qrLevel.Items.AddRange(["L","M","Q","H"]);
        _qrMargin=new NumericUpDown { Dock=DockStyle.Fill, Maximum=16, Font=Theme.Font(15) };
        _erpQr=new CheckBox { Text="Из ERP", Dock=DockStyle.Fill, Font=Theme.Font(15) };
        _qrOptions.Controls.Add(new Label { Text="Избыточность QR",Font=Theme.Font(15),Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft },0,0);
        _qrOptions.Controls.Add(_qrLevel,1,0);
        _qrOptions.Controls.Add(new Label {Text="Отступ, модулей",Font=Theme.Font(15),Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft },2,0);
        _qrOptions.Controls.Add(_qrMargin,3,0);
        _qrOptions.Controls.Add(_erpQr,4,0);
        _actions=new FlowLayoutPanel { Name="layoutActions", Dock=DockStyle.Fill, Margin=Padding.Empty, FlowDirection=FlowDirection.RightToLeft, WrapContents=false };
        _save=Theme.Button("Применить");
        _save.Size=new Size(130,34);
        _editFields=Theme.Button("Параметры подстановки");
        _editFields.Size=new Size(258,34);
        _actions.Controls.Add(_save);
        _actions.Controls.Add(_editFields);
        _fonts=Theme.Button("Шрифты");
        _fonts.Size=new Size(106,34);
        _actions.Controls.Add(_fonts);
        _samples=Theme.Button("Образец");
        _samples.Size=new Size(104,34);
        _actions.Controls.Add(_samples);
        _warning=Theme.Label("",14);
        _warning.Dock=DockStyle.Fill;
        _layout.Controls.Add(_header,0,0);
        _layout.Controls.Add(_preview,0,1);
        _layout.Controls.Add(_bindings,0,2);
        _layout.Controls.Add(_formats,0,3);
        _layout.Controls.Add(_qrOptions,0,4);
        _layout.Controls.Add(_actions,0,5);
        _layout.Controls.Add(_warning,0,6);
        Controls.Add(_layout);
    }
}
