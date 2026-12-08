using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class PreviewPrinterForm : Form {
    public PreviewPrinterForm()=>InitializeComponent();

    internal PreviewPrinterForm(PreviewPrinterChoice[] choices,MarkerId preferred) : this() {
        _printers.DataSource=choices;
        _printers.DisplayMember=nameof(PreviewPrinterChoice.Name);
        _printers.SelectedItem=choices.FirstOrDefault(printer=>printer.Id==preferred)??choices[0];
    }
    internal PreviewPrinterChoice SelectedPrinter=>(PreviewPrinterChoice)_printers.SelectedItem!;
}

internal static class ConfiguredPreviewPrinting {
    internal static async Task<string?> PrintAsync(Control owner,EquipmentClient client,LabelPreviewImage image,int dpi,CancellationToken ct) {
        try {
            var printers=await client.ListPreviewPrintersAsync(ct);
            if(owner.IsDisposed||ct.IsCancellationRequested)return null;
            if(printers.Length==0)throw new InvalidOperationException("В программе нет настроенных принтеров.");
            using var picker=new PreviewPrinterForm(printers,image.Info.Marker);
            if(picker.ShowDialog(owner)!=DialogResult.OK)return null;
            await client.PrintPreviewAsync(picker.SelectedPrinter.Id,image with {Info=image.Info with{Dpi=dpi}},ct);
            return null;
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(Exception ex){return ex.Message;}
        return null;
    }
}
