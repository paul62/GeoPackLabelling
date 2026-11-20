using System.Globalization;
using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

// Runs in the equipment service. UI/PLC workers never render a layout or wait on a font engine.
public sealed class MxlPrintRenderer(EquipmentOptions options,string root) : IPreparedPrintRenderer {
    private readonly RawTemplateRenderer _raw=new(options,root);
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>(await PrepareAsync(job,ct)).Prn;
    public async Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct) {
        var marker=options.Markers.Single(m=>m.Id==job.Marker);
        string templateFile=marker.TemplateFile,profileFile=marker.MxlProfileFile;
        if(job.Unit.LabelFields?.GetValueOrDefault("LabelTemplate") is {Length:>0} name) {
            if(!options.ErpArticles.Templates.TryGetValue(name,out var mapped))throw new InvalidDataException("Нет привязки макета ERP LabelTemplate: "+name);
            bool roll=job.Marker==PackLabelling.Contracts.MarkerId.Roll;
            templateFile=roll?mapped.RollMxl:mapped.PalletMxl;profileFile=roll?mapped.RollProfile:mapped.PalletProfile;
            if(!Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Для привязки макета ERP требуется MXL и профиль.");
        }
        if(string.IsNullOrWhiteSpace(templateFile))throw new InvalidDataException("У артикула не указан макет LabelTemplate. Выберите артикул с назначенным макетом.");
        if(!Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase)) {
            if(marker.Transport=="WindowsDriver")throw new InvalidDataException("WindowsDriver принимает только макеты .mxl, не .prn.");
            return new(await _raw.RenderAsync(job,ct));
        }
        string template=Inside(templateFile),profilePath=Inside(profileFile);
        byte[] bytes=await ReadAsync(template,5*1024*1024,ct),profileBytes=options.MxlProfiles.TryGetValue(profileFile,out var configuredProfile)?System.Text.Encoding.UTF8.GetBytes(configuredProfile):await ReadAsync(profilePath,65536,ct);
        if(profileBytes.Length>65536)throw new InvalidDataException("MXL profile is too large.");
        var profile=JsonSerializer.Deserialize<LabelProfile>(profileBytes,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Empty MXL profile.");
        var document=MxlDocument.Load(bytes);
        profile=MxlDataProfiles.Apply(options,templateFile,profile,document);
        profile.ComputedFields=SubstitutionFields.UsedBy(profile.ComputedFields,profile.RequiredFields(document).Concat(profile.JobBindings.Values).Append(profile.QrErrorCorrectionField));
        if(marker.Transport=="WindowsDriver") {
            if(profile.Language!="WindowsDriver")throw new InvalidDataException("Для WindowsDriver выберите Language=WindowsDriver в профиле MXL.");
            if(profile.Dpi!=marker.WindowsDpi)throw new InvalidDataException("Разрешение профиля MXL должно совпадать с WindowsDpi принтера.");
        } else if(profile.Language=="WindowsDriver")throw new InvalidDataException("PNG макет WindowsDriver нельзя передавать на FTP/TCP.");
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        if(job.Unit.LabelFields is not null)foreach(var pair in job.Unit.LabelFields)values.Add(pair.Key,pair.Value);
        PackLabelling.Contracts.QrRules.BindVariablePart(values);
        var common=new Dictionary<string,string> {
            ["PRODUCT_CODE"]=job.Unit.Product.Code,["PRODUCT_NAME"]=job.Unit.Product.Name,["BATCH"]=job.Unit.Product.Batch,
            ["BATCH_DATE"]=job.Unit.Product.BatchDate.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),
            ["BATCH_DATE_SHORT"]=job.Unit.Product.BatchDate.ToString("dd.MM.yy",CultureInfo.InvariantCulture),
            ["UNIT_NUMBER"]=job.Unit.Number,["LENGTH_M"]=job.Unit.LengthMetres.ToString("0.###",CultureInfo.InvariantCulture),
            ["ROLL_COUNT"]=job.Unit.RollCount.ToString(CultureInfo.InvariantCulture),["JOB_ID"]=job.Id.ToString("N"),
            ["JOB_SEQUENCE"]=job.Sequence.ToString(CultureInfo.InvariantCulture)
        };
        var sourceFields=new Dictionary<string,string>(values,StringComparer.Ordinal);
        foreach(var pair in common)sourceFields.TryAdd(pair.Key,pair.Value);
        var sources=SubstitutionFields.Evaluate(profile.ComputedFields,sourceFields).Fields;
        foreach(string computedName in profile.ComputedFields.Keys)values[computedName]=sources[computedName];
        foreach(var binding in profile.JobBindings) {
            if(binding.Value==PackLabelling.Contracts.QrRules.VariablePartField)continue;
            if(!common.TryGetValue(binding.Value,out var value) && !sources.TryGetValue(binding.Value,out value))throw new InvalidDataException("Unknown job binding: "+binding.Value);
            if(!profile.AllowDataBindingOverrides&&values.TryGetValue(binding.Key,out var existing) && existing!=value)
                throw new InvalidDataException("SQL field conflicts with a job binding: "+binding.Key);
            values[binding.Key]=value;
        }
        var qrFields=profile.Barcodes.Values.Where(b=>b.Symbology=="Qr").Select(b=>b.Field).Distinct(StringComparer.Ordinal).ToArray();
        PackLabelling.Contracts.QrRules.BindVariablePart(values,qrFields.Length==1?values.GetValueOrDefault(qrFields[0]):null);
        foreach(var binding in profile.JobBindings.Where(b=>b.Value==PackLabelling.Contracts.QrRules.VariablePartField)) {
            if(!values.TryGetValue(PackLabelling.Contracts.QrRules.VariablePartField,out var part))throw new InvalidDataException("Нельзя определить изменяемую часть QR: проверьте QRSiteAddress, QRManufacturer и готовый QR.");
            if(!profile.AllowDataBindingOverrides&&values.TryGetValue(binding.Key,out var existing)&&existing!=part)
                throw new InvalidDataException("SQL field conflicts with a job binding: "+binding.Key);
            values[binding.Key]=part;
        }
        var result=await Task.Run(()=>new MxlConverter().Convert(document,profile,values,ct),ct);
        return new(result.Prn,result.Png,result.Raster.Width,result.Raster.Height,profile.Dpi,profile.Rotation,profile.Language,result.Warnings.ToArray(),MxlDataProfiles.BlowAfterSensorMs(options,templateFile));
    }
    private string Inside(string file) {
        if(string.IsNullOrWhiteSpace(file))throw new InvalidDataException("MXL profile/template file is not configured.");
        string directory=TemplateStorage.Resolve(options,root)+Path.DirectorySeparatorChar;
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
