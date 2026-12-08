using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PrintAndApplyForm : Form
{

    public PrintAndApplyForm() => InitializeComponent();

    internal PrintAndApplyForm(MarkerId marker,uint? rollNumber=null) : this()
    {
        _caption.Text = marker == MarkerId.Roll ? _caption.Text : "Номер поддона";
        _input.KeyPress += (_, e) => e.Handled = !char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar);
        _input.TextChanged += (_, _) => _accept.Enabled = uint.TryParse(_input.Text, out var number) && number > 0;
        if(rollNumber is >0)
            _input.Text=rollNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ActiveControl=_input;
        _input.SelectAll();
    }

    internal string UnitNumber => _input.Text;
}
