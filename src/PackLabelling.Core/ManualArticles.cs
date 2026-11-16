using System.Collections.Immutable;
using System.Globalization;
using PackLabelling.Contracts;

namespace PackLabelling.Core;
public interface IManualArticleCatalog {
    Task CreateManualArticleAsync(ManualArticleDraft draft,CancellationToken ct);
}
public interface IEditableArticleCatalog {
    Task<ArticleEditView> ReadArticleForEditAsync(string code,CancellationToken ct);
    Task UpdateLocalArticleAsync(string code,string expectedVersion,ManualArticleDraft draft,CancellationToken ct);
}
public static class ManualArticles {
    public static string Version(ArticleRecord article)=>LabelIdentity.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(article,WireJson.Options));
    public static ArticleEditView ForEdit(ArticleRecord article)=>new(article.Code,Version(article),article.Fields.ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal));
    public static ArticleRecord Validate(ManualArticleDraft draft) {
        if(draft.Fields is null||draft.Fields.Count>ArticleFields.All.Length||draft.Fields.Keys.Any(key=>!ArticleFields.All.Any(f=>f.Name==key)))
            throw new ArgumentException("В артикуле переданы неизвестные поля.");
        var result=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
        foreach(var field in ArticleFields.All) {
            string? text=draft.Fields.GetValueOrDefault(field.Name)?.Trim();if(text=="")text=null;
            if(field.Required&&text is null)throw new ArgumentException("Заполните поле: "+field.Caption+".");
            if(text is not null) {
                if(field.Length>0&&text.Length>field.Length)throw new ArgumentException($"Поле «{field.Caption}» должно содержать не больше {field.Length} символов.");
                if(text.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t')))throw new ArgumentException("Недопустимые символы в поле: "+field.Caption+".");
                if(field.Type is "int" or "bool") {
                    if(!int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number<0||(field.Type=="bool"&&number>1))
                        throw new ArgumentException("Введите неотрицательное целое число в поле: "+field.Caption+".");
                    text=number.ToString(CultureInfo.InvariantCulture);
                }
                if(field.Type=="date"&&!DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                    throw new ArgumentException("Дата партии должна быть в формате ГГГГ-ММ-ДД.");
                if(field.Type=="ean"&&!ValidEan(text))throw new ArgumentException("Проверьте 13 цифр и контрольную цифру в поле: "+field.Caption+".");
                if(field.Name=="QRErrorCorrection"&&text is not ("L" or "M" or "Q" or "H"))throw new ArgumentException("Защита QR: выберите L, M, Q или H.");
            }
            result[field.Name]=text;
        }
        ArticleProductionRepository.RequireCode(result["ProductCode"]!);
        var article=new ArticleRecord(result.ToImmutable(),ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal).Add(ArticleFields.ManualOriginKey,"1"),DateTimeOffset.UtcNow);
        _=article.Product();return article;
    }
    private static bool ValidEan(string value) {
        if(value.Length!=13||value.Any(c=>c is <'0' or >'9'))return false;
        int sum=0;for(int i=0;i<12;i++)sum+=(value[i]-'0')*(i%2==0?1:3);
        return (10-sum%10)%10==value[12]-'0';
    }
}
