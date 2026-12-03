using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class LabelPreviewForm : Form
{

    public LabelPreviewForm() => InitializeComponent();

    internal LabelPreviewForm(EquipmentClient client) : this() => _preview.Connect(client);

    internal LabelPreviewForm(EquipmentClient client, bool online, LabelPreviewImage image) : this(client)
    {
        _preview.SetOnline(online);
        _preview.ShowImage(image);
    }

    internal PreviewsPanel Preview => _preview;
}
