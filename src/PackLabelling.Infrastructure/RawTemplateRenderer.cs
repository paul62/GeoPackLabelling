using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class RawTemplateRenderer(EquipmentOptions options,string root) : IPrintRenderer {
    public async Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct) {
        var marker=options.Markers.Single(m=>m.Id==job.Marker);
        var basePath=TemplateStorage.Resolve(options,root)+Path.DirectorySeparatorChar;
        var path=Path.GetFullPath(Path.Combine(basePath,marker.TemplateFile));
        if(!path.StartsWith(basePath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Template path is outside the template directory.");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding=Encoding.GetEncoding(marker.Encoding,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        var info=new FileInfo(path);
        if(!info.Exists)throw new FileNotFoundException("Не найден файл печати "+marker.TemplateFile+".");
        if(info.Length>5*1024*1024)throw new IOException("Файл печати превышает 5 МБ: "+marker.TemplateFile);
        string template=await File.ReadAllTextAsync(path,encoding,ct);
        if(!template.Contains("{{UNIT_NUMBER}}")||!template.Contains("{{PRODUCT_CODE}}"))
            throw new InvalidDataException("Print template must contain UNIT_NUMBER and PRODUCT_CODE variables.");
        var values=new Dictionary<string,string> {
            ["PRODUCT_CODE"]=job.Unit.Product.Code,["PRODUCT_NAME"]=job.Unit.Product.Name,
            ["BATCH"]=job.Unit.Product.Batch,["BATCH_DATE"]=job.Unit.Product.BatchDate.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),
            ["UNIT_NUMBER"]=job.Unit.Number,["LENGTH_M"]=job.Unit.LengthMetres.ToString("0.###",CultureInfo.InvariantCulture),
            ["ROLL_COUNT"]=job.Unit.RollCount.ToString(CultureInfo.InvariantCulture),
            ["JOB_SEQUENCE"]=job.Sequence.ToString(CultureInfo.InvariantCulture),["JOB_ID"]=job.Id.ToString("N"),
            ["COPIES"]="1"
        };
        foreach(var value in values.Values)
            if(value.Any(c=>!char.IsLetterOrDigit(c)&&!" ._-/+:()%".Contains(c)))
                throw new InvalidDataException("SQL data contains unsupported printer variable characters. Configure escaping for the actual printer language.");
        string result=Regex.Replace(template,@"\{\{([A-Z_]+)\}\}",m=>values.TryGetValue(m.Groups[1].Value,out var v)?v:throw new InvalidDataException("Unknown print variable: "+m.Value));
        return encoding.GetBytes(result);
    }
}
