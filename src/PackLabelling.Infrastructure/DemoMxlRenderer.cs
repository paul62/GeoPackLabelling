using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

// Only the supplied roll layout is demonstrated. No pallet layout is invented.
public sealed class DemoMxlRenderer(string root) : IPreparedPrintRenderer {
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>(await PrepareAsync(job,ct)).Prn;
    public async Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct) {
        if(job.Marker!=MarkerId.Roll)return new(System.Text.Encoding.UTF8.GetBytes("SIMULATION/"+job.Id));
        string directory=Path.Combine(root,"Templates","RollMxl");
        byte[] source=await File.ReadAllBytesAsync(Path.Combine(directory,"roll-qr.mxl"),ct);
        var profile=JsonSerializer.Deserialize<LabelProfile>(await File.ReadAllTextAsync(Path.Combine(directory,"roll-qr.profile.json"),ct))!;
        profile.Dpi=300;profile.Language="Fingerprint";profile.AllowFontSubstitution=true;
        var values=JsonSerializer.Deserialize<Dictionary<string,string>>(await File.ReadAllTextAsync(Path.Combine(directory,"roll-qr.demo-data.json"),ct))!;
        values["Номенклатура"]=job.Unit.Product.Name;values["НомерПартии"]=job.Unit.Product.Batch;
        values["ДатаВыпускаБезВека"]=job.Unit.Product.BatchDate.ToString("dd.MM.yy",System.Globalization.CultureInfo.InvariantCulture);
        values["УникКод"]=("TEST-ROLL-"+job.Unit.Number).PadRight(QrRules.Length,'0');
        var rendered=await Task.Run(()=>new MxlConverter().Convert(MxlDocument.Load(source),profile,values,ct),ct);
        return new(rendered.Prn,rendered.Png,rendered.Raster.Width,rendered.Raster.Height,300,0,"Fingerprint",
            new[]{"Имитация: тестовые поля, 300 dpi, Fingerprint."}.Concat(rendered.Warnings).ToArray());
    }
}
