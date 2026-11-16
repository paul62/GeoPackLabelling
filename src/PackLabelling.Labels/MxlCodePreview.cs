using System.Security.Cryptography;
using System.Text.Json;
using PackLabelling.Contracts;

namespace PackLabelling.Labels;

public sealed record PreviewCode(string Name,string Symbology,string Value);
public static class MxlCodePreview {
    internal static LabelProfile Profile(MxlDocument document,ArticlePreviewData? data)=>data?.ProfileJson is null?MxlFilePreview.ProfileFor(document):
        JsonSerializer.Deserialize<LabelProfile>(data.ProfileJson,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Пустой профиль MXL.");
    public static PreviewCode[] Describe(byte[] bytes,ArticlePreviewData? data,IReadOnlyList<PreviewCode>? edited=null) {
        var document=MxlDocument.Load(bytes);var profile=Profile(document,data);profile.Language="WindowsDriver";profile.Validate();
        return document.NamedItems.Where(n=>n.DrawingId is not null).Select(n=> {
            var previous=edited?.SingleOrDefault(c=>c.Name==n.Name);if(previous is not null)return previous;
            if(!profile.Barcodes.TryGetValue(n.Name,out var binding))return new PreviewCode(n.Name,"","");
            string value="";if(data is not null){string field=profile.JobBindings.GetValueOrDefault(binding.Field,binding.Field);value=data.Fields.GetValueOrDefault(field,"");}
            return new PreviewCode(n.Name,binding.Symbology,value);
        }).ToArray();
    }
    public static void Validate(PreviewCode code) {
        if(string.IsNullOrWhiteSpace(code.Value))throw new InvalidDataException("Введите значение кода «"+code.Name+"».");
        if(code.Symbology is not ("Qr" or "Ean13" or "Code128"))throw new InvalidDataException("Выберите тип кода «"+code.Name+"».");
        if(code.Symbology=="Qr")QrRules.Validate(code.Value);
        if(code.Symbology=="Ean13"&&!MxlConverter.ValidEan13(code.Value))throw new InvalidDataException("EAN-13 должен содержать 13 цифр с правильной контрольной цифрой.");
        if(code.Symbology=="Code128"&&(code.Value.Length is <1 or >128||code.Value.Any(c=>c is <' ' or >'~')))throw new InvalidDataException("Code 128: введите от 1 до 128 печатных символов ASCII.");
    }
    // Samples for manual preview only: no station identity, production counters or database writes.
    public static string Generate(string symbology,string? qrPrefix=null) {
        string Random(int count,string alphabet)=>new(Enumerable.Range(0,count).Select(_=>alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        if(symbology=="Qr") {
            qrPrefix??="";
            if(qrPrefix.Length>=QrRules.Length)throw new InvalidDataException("Префикс не оставляет места для изменяемой части QR.");
            return qrPrefix+Random(QrRules.Length-qrPrefix.Length,"0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");
        }
        if(symbology=="Code128")return Random(LogisticsRules.Length,"0123456789");
        if(symbology=="Ean13") {
            string digits=Random(12,"0123456789");int sum=digits.Select((c,i)=>(c-'0')*(i%2==0?1:3)).Sum();return digits+((10-sum%10)%10).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        throw new InvalidDataException("Сначала выберите тип кода.");
    }
    internal static HashSet<string> Apply(MxlDocument document,LabelProfile profile,Dictionary<string,string> values,IReadOnlyList<PreviewCode>? codes) {
        var filled=new HashSet<string>(StringComparer.Ordinal);
        if(codes is null)return filled;
        var used=new Dictionary<string,string>(StringComparer.Ordinal);var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var code in codes) {
            if(!names.Add(code.Name))throw new InvalidDataException("Повторная привязка кода: "+code.Name);
            if(!document.NamedItems.Any(n=>n.Name==code.Name&&n.DrawingId is not null))throw new InvalidDataException("В MXL нет именованного рисунка: "+code.Name);
            Validate(code);
            if(!profile.Barcodes.TryGetValue(code.Name,out var binding))profile.Barcodes[code.Name]=binding=new(){Field="__preview_code_"+names.Count,Symbology=code.Symbology};
            binding.Symbology=code.Symbology;
            string captionName=code.Name+"_text";
            if(!profile.NamedTextFields.ContainsKey(captionName)&&document.NamedItems.Any(n=>n.Name==captionName&&n.Range is not null))profile.NamedTextFields[captionName]=binding.Field;
            if(binding.Field==LogisticsRules.PayloadField)LogisticsRules.Validate(code.Value);
            string field=profile.JobBindings.GetValueOrDefault(binding.Field,binding.Field);
            if(used.TryGetValue(field,out var previous)&&previous!=code.Value)throw new InvalidDataException("Рисунки с общим полем должны содержать одинаковое значение: "+field);
            used[field]=code.Value;values[binding.Field]=values[field]=code.Value;filled.Add(binding.Field);filled.Add(field);
            foreach(var alias in profile.JobBindings.Where(b=>b.Value==field||b.Value==binding.Field)){values[alias.Key]=code.Value;filled.Add(alias.Key);}
            if(binding.Field==LogisticsRules.PayloadField){values[LogisticsRules.CaptionField]=code.Value;filled.Add(LogisticsRules.CaptionField);}
        }
        return filled;
    }
    public static ArticleMxlPreviewResult Render(byte[] bytes,ArticlePreviewData? data,IReadOnlyList<PreviewCode> codes,CancellationToken ct=default) {
        if(data is null) {
            var document=MxlDocument.Load(bytes);var profile=Profile(document,null);var fields=profile.RequiredFields(document);
            data=new(new("","","",default),MarkerId.Roll,fields.Select((f,i)=>(f,v:"["+(i+1)+"]")).ToDictionary(p=>p.f,p=>p.v,StringComparer.Ordinal),null,
                fields.Select((f,i)=>"["+(i+1)+"] — "+f).ToArray());
        }
        var result=ArticleMxlPreview.Render(bytes,data,ct,codes);
        return result with{Image=result.Image with{Warnings=["Коды введены вручную или созданы как образцы для просмотра. Производственные коды и рабочая партия не изменены.",..result.Image.Warnings]}};
    }
}
