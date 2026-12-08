using System.Text.Json;
using PackLabelling.Contracts;

namespace PackLabelling.Labels;

public sealed record ArticleMxlPreviewResult(LabelConversion Image,int Dpi,string[] MissingFields,int Rotation=0);
public static class ArticleMxlPreview {
    public static ArticleMxlPreviewResult Render(byte[] bytes,ArticlePreviewData data,CancellationToken ct=default,IReadOnlyList<PreviewCode>? codes=null,bool blankMissing=false) {
        var document=MxlDocument.Load(bytes);
        var profile=data.ProfileJson is null?MxlFilePreview.ProfileFor(document):
            JsonSerializer.Deserialize<LabelProfile>(data.ProfileJson,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Пустой профиль MXL.");
        profile.Language="WindowsDriver";profile.Validate();
        profile=MxlDataProfile.Read(JsonSerializer.Serialize(profile)).Apply(profile,document);
        var computed=SubstitutionFields.Evaluate(profile.ComputedFields,data.Fields,preview:true,blankMissing:blankMissing);
        var values=computed.Fields;
        QrRules.BindVariablePart(values);
        var sources=new Dictionary<string,string>(values,StringComparer.Ordinal);
        var missing=new HashSet<string>(StringComparer.Ordinal);var warnings=new List<string>(data.Warnings);
        if(computed.Missing.Length>0)warnings.Add("Нет данных для пользовательских подстановок: "+string.Join(", ",computed.Missing));
        foreach(var binding in profile.JobBindings) {
            if(binding.Value==QrRules.VariablePartField)continue;
            if(!sources.TryGetValue(binding.Value,out var value)||string.IsNullOrWhiteSpace(value)){missing.Add(binding.Key);continue;}
            if(!profile.AllowDataBindingOverrides&&values.TryGetValue(binding.Key,out var existing)&&existing!=value)throw new InvalidDataException("Поле артикула конфликтует с привязкой профиля: "+binding.Key);
            values[binding.Key]=value;
        }
        var filled=MxlCodePreview.Apply(document,profile,values,codes);
        missing.ExceptWith(filled);
        var qrFields=profile.Barcodes.Values.Where(b=>b.Symbology=="Qr").Select(b=>b.Field).Distinct(StringComparer.Ordinal).ToArray();
        QrRules.BindVariablePart(values,qrFields.Length==1?values.GetValueOrDefault(qrFields[0]):null);
        foreach(var binding in profile.JobBindings.Where(b=>b.Value==QrRules.VariablePartField)) {
            if(!values.TryGetValue(QrRules.VariablePartField,out var part)){missing.Add(binding.Key);continue;}
            if(!profile.AllowDataBindingOverrides&&sources.TryGetValue(binding.Key,out var existing)&&existing!=part)
                throw new InvalidDataException("Поле артикула конфликтует с привязкой профиля: "+binding.Key);
            values[binding.Key]=part;
        }
        // A file opened by the operator need not contain every named item from
        // the selected marker's profile. Only apply bindings to items in this file.
        foreach(string name in profile.NamedTextFields.Keys.ToArray())if(!document.NamedItems.Any(n=>n.Name==name&&n.Range is not null))profile.NamedTextFields.Remove(name);
        foreach(string name in profile.Barcodes.Keys.ToArray())if(!document.NamedItems.Any(n=>n.Name==name&&n.DrawingId is not null))profile.Barcodes.Remove(name);
        foreach(string field in profile.RequiredFields(document))if(!values.TryGetValue(field,out var value)||string.IsNullOrWhiteSpace(value))missing.Add(field);
        var hiddenDrawings=new HashSet<int>();
        foreach(var named in document.NamedItems.Where(n=>n.DrawingId is not null)) {
            if(!profile.Barcodes.TryGetValue(named.Name,out var binding)){warnings.Add("Нет привязки кода «"+named.Name+"»: показан исходный рисунок.");continue;}
            if(missing.Contains(binding.Field)){
                if(blankMissing)hiddenDrawings.Add(named.DrawingId!.Value);
                profile.Barcodes.Remove(named.Name);continue;
            }
            try {
                string value=values[binding.Field];
                if(binding.Symbology=="Qr")QrRules.Validate(value);
                if(binding.Symbology=="Ean13"&&!MxlConverter.ValidEan13(value))throw new InvalidDataException("Неверный EAN-13.");
                if(binding.Symbology=="Code128"&&binding.Field==LogisticsRules.PayloadField)LogisticsRules.Validate(value);
            } catch(InvalidDataException ex){warnings.Add("Код «"+named.Name+"» не заполнен: "+ex.Message);profile.Barcodes.Remove(named.Name);missing.Add(binding.Field);if(blankMissing)hiddenDrawings.Add(named.DrawingId!.Value);}
        }
        foreach(string field in missing)values[field]=blankMissing?"":"[?]";
        var result=new MxlConverter().Convert(document,profile,values,ct,previewOnly:true,hiddenDrawings:blankMissing?hiddenDrawings:null);
        if(missing.Count>0)warnings.Add((blankMissing?"Пустые поля: ":"Незаполненные поля показаны как [?]: ")+string.Join(", ",missing.Order(StringComparer.Ordinal))+".");
        return new(result with{Warnings=warnings.Concat(result.Warnings).Distinct(StringComparer.Ordinal).ToArray()},profile.Dpi,missing.Order(StringComparer.Ordinal).ToArray(),profile.Rotation);
    }
}
