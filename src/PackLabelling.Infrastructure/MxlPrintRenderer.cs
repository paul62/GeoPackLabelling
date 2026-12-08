using System.Globalization;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

// Runs in the equipment service. UI/PLC workers never render a layout or wait on a font engine.
public sealed class MxlPrintRenderer(EquipmentOptions options,string root) : IPreparedPrintRenderer,IPrintTemplateValidator {
    private string DirectoryPath=>TemplateStorage.Resolve(options,root);
    private readonly RawTemplateRenderer _raw=new(options,root);
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct)=>(await PrepareAsync(job,ct)).Prn;
    private (MarkerOptions Marker,string Template,string Profile) Resolve(UnitData unit,PackLabelling.Contracts.MarkerId id) {
        var marker=options.Markers.Single(m=>m.Id==id);
        string? erp=ArticleTemplateCatalog.ErpTemplate(options,id,unit.LabelFields?.GetValueOrDefault("LabelTemplate"),
            unit.LabelFields?.GetValueOrDefault("PalletLabelTemplate"),DirectoryPath);
        string? manual=unit.LabelFields?.GetValueOrDefault(ManualArticles.FrozenMxl(id));
        var (file,profile)=ArticleTemplateCatalog.Resolve(options,marker,erp,manual,unit.LabelFields?.GetValueOrDefault(ManualArticles.FrozenAutoMxl(id)),DirectoryPath);
        if(string.IsNullOrWhiteSpace(file))throw new InvalidDataException("Назначьте макет артикулу.");
        if((marker.Transport=="WindowsDriver"||!string.IsNullOrWhiteSpace(erp))&&!Path.GetExtension(file).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Назначьте макет MXL артикулу.");
        return(marker,file,profile);
    }
    public void ValidateTemplate(UnitData unit,PackLabelling.Contracts.MarkerId id) {
        var (marker,file,profile)=Resolve(unit,id);
        string path=ArticleTemplateCatalog.Inside(options,root,file);
        var info=new FileInfo(path);
        if(!info.Exists)throw new FileNotFoundException("Добавьте файл макета "+file+".");
        if(info.Length>5*1024*1024)throw new InvalidDataException("Файл макета превышает 5 МБ: "+file);
        if(!Path.GetExtension(file).Equals(".mxl",StringComparison.OrdinalIgnoreCase))return;
        if(marker.Transport!="WindowsDriver"&&!options.MxlProfiles.ContainsKey(profile)&&
            (string.IsNullOrEmpty(profile)||!File.Exists(ArticleTemplateCatalog.Inside(options,root,profile))))
            throw new FileNotFoundException("Добавьте профиль формата печати для "+file+".");
        if(MxlProfileFiles.ReadForTemplate(options,DirectoryPath,file) is null&&MxlProfileFiles.ReadForKind(DirectoryPath,id) is null&&unit.LabelFields?.GetValueOrDefault(ManualArticles.FrozenProfile(id)) is {} selected)
            _=MxlProfileFiles.Read(options,DirectoryPath,selected);
    }
    public async Task<PreparedPrint> PrepareAsync(PrintJob job,CancellationToken ct) {
        var (marker,templateFile,profileFile)=Resolve(job.Unit,job.Marker);
        if(!Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
            return new(await _raw.RenderAsync(job,ct));
        string template=ArticleTemplateCatalog.Inside(options,root,templateFile);
        byte[] bytes=await ReadAsync(template,5*1024*1024,ct);
        var document=MxlDocument.Load(bytes);
        var profile=await ReadPrintingProfileAsync(options,root,marker,profileFile,document,ct);
        var templateBindings=MxlProfileFiles.ReadForTemplate(options,DirectoryPath,templateFile);
        profile=MxlProfileFiles.Apply(options,DirectoryPath,job.Marker,templateFile,
            job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.FrozenProfile(job.Marker)),profile,document,templateBindings);
        profile.ComputedFields=SubstitutionFields.UsedBy(profile.ComputedFields,profile.RequiredFields(document).Concat(profile.JobBindings.Values).Append(profile.QrErrorCorrectionField));
        if(marker.Transport=="WindowsDriver") {
            if(profile.Language!="WindowsDriver")throw new InvalidDataException("Для WindowsDriver выберите Language=WindowsDriver в профиле MXL.");
            if(profile.Dpi!=marker.WindowsDpi)throw new InvalidDataException("Разрешение профиля MXL должно совпадать с WindowsDpi принтера.");
        } else if(profile.Language=="WindowsDriver")throw new InvalidDataException("PNG макет WindowsDriver нельзя передавать на FTP/TCP.");
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        if(job.Unit.LabelFields is not null)foreach(var pair in job.Unit.LabelFields)if(!pair.Key.StartsWith("__packlabelling_",StringComparison.Ordinal))values.Add(pair.Key,pair.Value);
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
        var sources=SubstitutionFields.Evaluate(profile.ComputedFields,sourceFields,blankMissing:templateBindings is not null).Fields;
        var optionalText=new HashSet<string>(StringComparer.Ordinal);
        if(templateBindings is not null) {
            var codeFields=profile.Barcodes.Values.Select(barcode=>barcode.Field).ToHashSet(StringComparer.Ordinal);
            foreach(string field in profile.RequiredFields(document)) {
                if(codeFields.Contains(field))continue;
                string source=profile.JobBindings.GetValueOrDefault(field,field);
                if(profile.ComputedFields.ContainsKey(source)||ArticleFields.All.Any(erp=>erp.Name==source&&!erp.Required&&erp.Type=="text")) {
                    optionalText.Add(field);
                    if(!sources.ContainsKey(source))sources[source]="";
                    if(!profile.JobBindings.ContainsKey(field))values.TryAdd(field,sources[source]);
                }
            }
        }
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
        var result=await Task.Run(()=>new MxlConverter().Convert(document,profile,values,ct,optionalTextFields:optionalText),ct);
        var empty=optionalText.Where(field=>string.IsNullOrWhiteSpace(values.GetValueOrDefault(field))).Order(StringComparer.Ordinal).ToArray();
        string[] warnings=empty.Length==0?result.Warnings.ToArray():[..result.Warnings,"Пустые поля: "+string.Join(", ",empty)];
        return new(result.Prn,result.Png,result.Raster.Width,result.Raster.Height,profile.Dpi,profile.Rotation,profile.Language,warnings,
            templateBindings?.BlowAfterSensorMs??MxlDataProfiles.BlowAfterSensorMs(options,templateFile),
            marker.Transport=="WindowsDriver"?(templateBindings is null?MxlDataProfiles.WindowsMedia(options,templateFile):templateBindings.WindowsMedia):null);
    }
    internal static async Task<LabelProfile> ReadPrintingProfileAsync(EquipmentOptions options,string root,MarkerOptions marker,
        string profileFile,MxlDocument document,CancellationToken ct) {
        string? json=options.MxlProfiles.GetValueOrDefault(profileFile);
        if(json is null&&!string.IsNullOrEmpty(profileFile)) {
            string path=ArticleTemplateCatalog.Inside(options,root,profileFile);
            if(File.Exists(path))json=System.Text.Encoding.UTF8.GetString(await ReadAsync(path,65536,ct)).TrimStart('\uFEFF');
        }
        if(json is not null) {
            if(System.Text.Encoding.UTF8.GetByteCount(json)>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
            return JsonSerializer.Deserialize<LabelProfile>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
                ??throw new InvalidDataException("Пустой профиль MXL.");
        }
        if(marker.Transport!="WindowsDriver")throw new FileNotFoundException("Профиль формата печати не найден.");
        var native=MxlFilePreview.ProfileFor(document);
        native.Dpi=marker.WindowsDpi;
        return native;
    }
    private static async Task<byte[]> ReadAsync(string path,int limit,CancellationToken ct) {
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>limit)throw new InvalidDataException("MXL profile/template is too large.");
        byte[] bytes=new byte[stream.Length];await stream.ReadExactlyAsync(bytes,ct);return bytes;
    }
}
