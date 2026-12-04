using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PrintAndApplyForm : Form
{

    public PrintAndApplyForm() => InitializeComponent();

    internal PrintAndApplyForm(MarkerId marker) : this()
    {
        _caption.Text = marker == MarkerId.Roll ? _caption.Text : "Номер поддона";
        _input.KeyPress += (_, e) => e.Handled = !char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar);
        _input.TextChanged += (_, _) => _accept.Enabled = uint.TryParse(_input.Text, out var number) && number > 0;
    }

    internal string UnitNumber => _input.Text;
}
