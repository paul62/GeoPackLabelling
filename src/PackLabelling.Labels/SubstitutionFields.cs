using System.Text;
using System.Text.RegularExpressions;
using PackLabelling.Contracts;

namespace PackLabelling.Labels;

public sealed record SubstitutionResult(Dictionary<string,string> Fields,string[] Missing);
public static class SubstitutionFields {
    private sealed record Part(string Text,bool Field);
    private static readonly Regex Name=new(@"^[\p{L}_][\p{L}\p{N}_]{0,127}$",RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Reserved=ArticleFields.All.Select(f=>f.Name).Concat(new[]{"ProductCode","PRODUCT_CODE","PRODUCT_NAME","BATCH","BATCH_DATE","BATCH_DATE_SHORT","UNIT_NUMBER","LENGTH_M","ROLL_COUNT","JOB_ID","JOB_SEQUENCE","УникКод",QrRules.VariablePartField}).ToHashSet(StringComparer.Ordinal);
    public static void Validate(IReadOnlyDictionary<string,string> definitions) {
        if(definitions.Count>32)throw new InvalidDataException("Допускается до 32 пользовательских подстановок.");
        foreach(var pair in definitions) {
            if(!Name.IsMatch(pair.Key)||Reserved.Contains(pair.Key)||pair.Key.StartsWith("__",StringComparison.Ordinal))throw new InvalidDataException("Укажите уникальное имя пользовательского поля до 128 символов: "+pair.Key);
            _=Parse(pair.Value);
        }
        var done=new HashSet<string>(StringComparer.Ordinal);var active=new HashSet<string>(StringComparer.Ordinal);
        void Visit(string key) {
            if(done.Contains(key))return;
            if(!active.Add(key))throw new InvalidDataException("Циклическая ссылка в пользовательских полях: "+key);
            foreach(var part in Parse(definitions[key]).Where(p=>p.Field))if(definitions.ContainsKey(part.Text))Visit(part.Text);
            active.Remove(key);done.Add(key);
        }
        foreach(string key in definitions.Keys)Visit(key);
    }
    public static SubstitutionResult Evaluate(IReadOnlyDictionary<string,string> definitions,IReadOnlyDictionary<string,string> source,bool preview=false,bool blankMissing=false) {
        Validate(definitions);
        if(definitions.Keys.Any(source.ContainsKey))throw new InvalidDataException("Имя пользовательской подстановки совпадает с полем ERP: "+definitions.Keys.First(source.ContainsKey));
        var values=new Dictionary<string,string>(source,StringComparer.Ordinal);var missing=new HashSet<string>(StringComparer.Ordinal);
        string Resolve(string key) {
            if(values.TryGetValue(key,out var existing)) {
                if(blankMissing&&string.IsNullOrWhiteSpace(existing))missing.Add(key);
                return existing;
            }
            if(!definitions.TryGetValue(key,out var template)) {
                if(!preview&&!(blankMissing&&ArticleFields.All.Any(field=>field.Name==key&&!field.Required)))
                    throw new InvalidDataException("Нет поля ERP для пользовательской подстановки: "+key);
                missing.Add(key);return blankMissing?"":"[?]";
            }
            var result=new StringBuilder();
            foreach(var part in Parse(template)) {
                result.Append(part.Field?Resolve(part.Text):part.Text);
                if(result.Length>2048)throw new InvalidDataException("Результат пользовательского поля превышает 2048 символов: "+key);
            }
            return values[key]=blankMissing?Regex.Replace(result.ToString(),@"[ \t]{2,}"," ").Trim():result.ToString();
        }
        foreach(string key in definitions.Keys)Resolve(key);
        return new(values,missing.Order(StringComparer.Ordinal).ToArray());
    }
    public static Dictionary<string,string> UsedBy(IReadOnlyDictionary<string,string> definitions,IEnumerable<string> fields) {
        var used=new HashSet<string>(StringComparer.Ordinal);
        void Visit(string key) {
            if(!definitions.ContainsKey(key)||!used.Add(key))return;
            foreach(var part in Parse(definitions[key]).Where(p=>p.Field))Visit(part.Text);
        }
        foreach(string field in fields)Visit(field);
        return definitions.Where(p=>used.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
    }
    private static List<Part> Parse(string template) {
        if(template is null||template.Length>2048)throw new InvalidDataException("Шаблон пользовательского поля должен содержать до 2048 символов.");
        var result=new List<Part>();var text=new StringBuilder();
        for(int i=0;i<template.Length;i++) {
            char c=template[i];
            if((c=='{'||c=='}')&&i+1<template.Length&&template[i+1]==c){text.Append(c);i++;continue;}
            if(c=='}')throw new InvalidDataException("Лишняя закрывающая скобка в подстановке.");
            if(c!='{'){text.Append(c);continue;}
            if(text.Length>0){result.Add(new(text.ToString(),false));text.Clear();}
            int end=template.IndexOf('}',i+1);
            if(end<0)throw new InvalidDataException("Не закрыта ссылка {ИмяПоля}.");
            string field=template[(i+1)..end];
            if(!Name.IsMatch(field))throw new InvalidDataException("Неверное имя поля в подстановке: "+field);
            if(field is "УникКод"||field==QrRules.VariablePartField)throw new InvalidDataException("QR и его изменяемую часть привязывайте напрямую. Пользовательские шаблоны составляются из полей ERP и констант.");
            result.Add(new(field,true));i=end;
        }
        if(text.Length>0)result.Add(new(text.ToString(),false));return result;
    }
}
