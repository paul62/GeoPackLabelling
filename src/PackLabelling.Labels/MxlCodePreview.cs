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
        var result=new List<PreviewCode>();
        foreach(var item in document.NamedItems.Where(item=>item.DrawingId is not null)) {
            var binding=profile.Barcodes.GetValueOrDefault(item.Name);
            string? type=TargetType(item.Name,binding,profile);
            if(type is null)continue;
            var previous=edited?.SingleOrDefault(code=>code.Name==item.Name && code.Symbology==type);
            string value="";
            if(previous is not null)value=previous.Value;
            else if(data is not null&&binding is not null) {
                string field=profile.JobBindings.GetValueOrDefault(binding.Field,binding.Field);
                value=data.Fields.GetValueOrDefault(field,"");
            }
            result.Add(new(item.Name,type,value));
        }
        return result.ToArray();
    }
    private static string? NamedType(string name) {
        string normalized=name.Replace("-","",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal);
        if(HasCodePrefix(normalized,"EAN13"))return "Ean13";
        if(HasCodePrefix(normalized,"CODE128"))return "Code128";
        if(HasCodePrefix(normalized,"QR")||HasCodePrefix(normalized,"QRкод")||HasCodePrefix(normalized,"QRCode"))return "Qr";
        return null;
    }
    private static bool HasCodePrefix(string name,string prefix) => name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)
        && (name.Length==prefix.Length || name[prefix.Length]=='_' || char.IsAsciiDigit(name[prefix.Length]));

    private static string? TargetType(string name,BarcodeBinding? binding,LabelProfile profile) {
        string? named=NamedType(name);
        if(binding is null)return named;
        if(named is not null && named!=binding.Symbology)return null;
        if(binding.Symbology=="Code128" && named!="Code128" &&
            profile.JobBindings.GetValueOrDefault(binding.Field,binding.Field)!=LogisticsRules.PayloadField)return null;
        return binding.Symbology;
    }

    private static int NamedRotation(string name) {
        // The supplied MXL layouts use the same suffix as the 1C code areas.
        int separator=name.LastIndexOf("_У",StringComparison.OrdinalIgnoreCase);
        return separator>=0&&int.TryParse(name.AsSpan(separator+2),out int angle)&&angle is 90 or 180 or 270?angle:0;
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
            var binding=profile.Barcodes.GetValueOrDefault(code.Name);
            string? expected=TargetType(code.Name,binding,profile);
            if(expected!=code.Symbology)throw new InvalidDataException($"Тип кода не соответствует области «{code.Name}».");
            if(binding is null) {
                binding=new(){Field="__preview_code_"+names.Count,Symbology=code.Symbology,Rotation=NamedRotation(code.Name)};
                profile.Barcodes.Add(code.Name,binding);
            }
            string captionName=code.Name+"_text";
            if(!profile.NamedTextFields.ContainsKey(captionName)&&document.NamedItems.Any(n=>n.Name==captionName&&n.Range is not null))profile.NamedTextFields[captionName]=binding.Field;
            string field=profile.JobBindings.GetValueOrDefault(binding.Field,binding.Field);
            bool logistics=binding.Symbology=="Code128";
            if(logistics)LogisticsRules.Validate(code.Value);
            if(used.TryGetValue(field,out var previous)&&previous!=code.Value)throw new InvalidDataException("Рисунки с общим полем должны содержать одинаковое значение: "+field);
            used[field]=code.Value;values[binding.Field]=values[field]=code.Value;filled.Add(binding.Field);filled.Add(field);
            foreach(var alias in profile.JobBindings.Where(b=>b.Value==field||b.Value==binding.Field)){values[alias.Key]=code.Value;filled.Add(alias.Key);}
            if(logistics){values[LogisticsRules.CaptionField]=code.Value;filled.Add(LogisticsRules.CaptionField);}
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
