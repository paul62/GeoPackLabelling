using System.Globalization;
using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

// Runs in the equipment service. UI/PLC workers never render a layout or wait on a font engine.
public sealed class MxlPrintRenderer(EquipmentOptions options,string root) : IPrintRenderer, ILabelPreviewRenderer {
    private readonly RawTemplateRenderer _raw=new(options,root);
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct) {
        var marker=options.Markers.Single(m=>m.Id==job.Marker);
        if(!Path.GetExtension(marker.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))return await _raw.RenderAsync(job,ct);
        return (await ConvertAsync(job,marker,ct,false)).Prn;
    }
    public async Task<LabelPreviewData> PreviewAsync(MarkerId markerId,UnitData unit,CancellationToken ct) {
        var marker=options.Markers.Single(m=>m.Id==markerId);
        if(!Path.GetExtension(marker.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Для маркиратора настроен PRN, а не MXL.");
        if(unit.Kind!=(markerId==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidDataException("Тип изделия не соответствует маркиратору.");
        var job=new PrintJob(Guid.Empty,"preview",markerId,unit,0,JobStage.Queued);
        var conversion=await ConvertAsync(job,marker,ct,true);
        if(conversion.Png.Length>2*1024*1024)throw new InvalidDataException("Изображение предпросмотра слишком велико.");
        var profile=await ReadProfileAsync(Inside(marker.MxlProfileFile),ct);
        return new(markerId,unit.Number,conversion.Png,conversion.Raster.Width,conversion.Raster.Height,profile.Dpi,profile.Rotation,conversion.Warnings.ToArray());
    }
    private static async Task<LabelProfile> ReadProfileAsync(string path,CancellationToken ct) {
        var bytes=await ReadAsync(path,65536,ct);
        return JsonSerializer.Deserialize<LabelProfile>(bytes,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Empty MXL profile.");
    }
    private async Task<LabelConversion> ConvertAsync(PrintJob job,MarkerOptions marker,CancellationToken ct,bool preview) {
        string template=Inside(marker.TemplateFile),profilePath=Inside(marker.MxlProfileFile);
        byte[] bytes=await ReadAsync(template,5*1024*1024,ct);
        var profile=await ReadProfileAsync(profilePath,ct);
        if(preview && profile.JobBindings.Values.Any(x=>x is "JOB_ID" or "JOB_SEQUENCE"))
            throw new InvalidDataException("Предпросмотр невозможен: макет содержит поля идентификатора или последовательности будущего задания.");
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        if(job.Unit.LabelFields is not null)foreach(var pair in job.Unit.LabelFields)values.Add(pair.Key,pair.Value);
        var common=new Dictionary<string,string> {
            ["PRODUCT_CODE"]=job.Unit.Product.Code,["PRODUCT_NAME"]=job.Unit.Product.Name,["BATCH"]=job.Unit.Product.Batch,
            ["BATCH_DATE"]=job.Unit.Product.BatchDate.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),
            ["BATCH_DATE_SHORT"]=job.Unit.Product.BatchDate.ToString("dd.MM.yy",CultureInfo.InvariantCulture),
            ["UNIT_NUMBER"]=job.Unit.Number,["LENGTH_M"]=job.Unit.LengthMetres.ToString("0.###",CultureInfo.InvariantCulture),
            ["ROLL_COUNT"]=job.Unit.RollCount.ToString(CultureInfo.InvariantCulture),["JOB_ID"]=job.Id.ToString("N"),
            ["JOB_SEQUENCE"]=job.Sequence.ToString(CultureInfo.InvariantCulture)
        };
        foreach(var binding in profile.JobBindings) {
            if(!common.TryGetValue(binding.Value,out var value))throw new InvalidDataException("Unknown job binding: "+binding.Value);
            if(values.TryGetValue(binding.Key,out var existing) && existing!=value)
                throw new InvalidDataException("SQL field conflicts with a job binding: "+binding.Key);
            values[binding.Key]=value;
        }
        return await Task.Run(()=>new MxlConverter().Convert(MxlDocument.Load(bytes),profile,values,ct,includePreview:preview),ct);
    }
    private string Inside(string file) {
        if(string.IsNullOrWhiteSpace(file))throw new InvalidDataException("MXL profile/template file is not configured.");
        string directory=Path.GetFullPath(Path.Combine(root,options.TemplatesDirectory))+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(directory,file));
        if(!path.StartsWith(directory,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("MXL profile/template escapes the template directory.");
        return path;
    }
    private static async Task<byte[]> ReadAsync(string path,int limit,CancellationToken ct) {
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>limit)throw new InvalidDataException("MXL profile/template is too large.");
        byte[] bytes=new byte[stream.Length];await stream.ReadExactlyAsync(bytes,ct);return bytes;
    }
}
