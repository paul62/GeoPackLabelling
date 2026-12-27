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
    Task DeleteLocalArticleAsync(string code,string expectedVersion,CancellationToken ct)=>throw new NotSupportedException("Удаление артикулов не поддерживается.");
}
public interface IArticleTemplateCatalog {
    ArticleTemplateChoices List(CancellationToken ct);
    void Validate(ArticleTemplateSelection templates,CancellationToken ct);
    ArticleTemplateSelection ForEditor(ArticleEditView article)=>article.Templates??new();
}
public static class ManualArticles {
    private const string ManualRollMxl="__packlabelling_roll_mxl";
    private const string ManualPalletMxl="__packlabelling_pallet_mxl";
    private const string TemplateSelectionKey="__packlabelling_article_templates";
    public const string LineRequestKey="__packlabelling_line_request";
    public const string ApplicationCycleKey="__packlabelling_apply_cycle";

    public static UnitData WithLineRequest(UnitData unit,string key)=>
        unit with{LabelFields=(unit.LabelFields??ImmutableSortedDictionary<string,string>.Empty).SetItem(LineRequestKey,key)};

    public static string? RecoveryLineRequest(UnitData unit,string originalRequestKey)=>
        unit.LabelFields?.GetValueOrDefault(LineRequestKey)??
        (originalRequestKey.StartsWith("manual/",StringComparison.Ordinal)?null:originalRequestKey);
    public static string FrozenProfile(MarkerId marker)=>"__packlabelling_profile_"+marker;
    public static string FrozenAutoMxl(MarkerId marker)=>"__packlabelling_auto_template_"+marker;
    public static string FrozenMxl(MarkerId marker)=>"__packlabelling_template_"+marker;
    public static ArticleTemplateSelection Templates(IReadOnlyDictionary<string,string> local) =>
        local.TryGetValue(TemplateSelectionKey,out var saved)
            ?System.Text.Json.JsonSerializer.Deserialize<ArticleTemplateSelection>(saved,WireJson.Options)??new()
            :new(local.GetValueOrDefault(ManualRollMxl),local.GetValueOrDefault(ManualPalletMxl));
    public static ArticleTemplateSelection Normalize(ArticleTemplateSelection templates) {
        string? PathValue(string? file) {
            if(string.IsNullOrEmpty(file))return null;
            string path=file.Replace('\\','/');
            if(path.Length>260||path.Any(char.IsControl)||path.Contains(':')||path.Split('/').Any(p=>p is "" or "." or "..")||
                !Path.GetExtension(path).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выберите макет MXL из списка.");
            return path;
        }
        string? Profile(string? name) {
            if(string.IsNullOrWhiteSpace(name))return null;
            if(name.Length>128||name.Any(char.IsControl))throw new ArgumentException("Выберите профиль из списка.");
            return name;
        }
        return new(PathValue(templates.RollMxl),PathValue(templates.PalletMxl),
            Profile(templates.RollProfile),Profile(templates.PalletProfile),
            PathValue(templates.AutoRollMxl),PathValue(templates.AutoPalletMxl),
            Profile(templates.AutoRollProfile),Profile(templates.AutoPalletProfile));
    }
    public static ImmutableSortedDictionary<string,string> WithTemplates(ImmutableSortedDictionary<string,string> local,ArticleTemplateSelection? value) {
        if(value is null)return local;
        var normalized=Normalize(value);
        local=local.Remove(ManualRollMxl).Remove(ManualPalletMxl);
        return normalized==new ArticleTemplateSelection()?local.Remove(TemplateSelectionKey):
            local.SetItem(TemplateSelectionKey,System.Text.Json.JsonSerializer.Serialize(normalized,WireJson.Options));
    }
    public static string Version(ArticleRecord article)=>LabelIdentity.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
        article with{Fields=article.Fields.Remove("BatchNumber").Remove("BatchDate"),
            LocalFields=article.LocalFields.Remove(BatchCoordinator.MetadataKey).Remove(BatchCoordinator.ActiveKey)},WireJson.Options));
    public static ArticleEditView ForEdit(ArticleRecord article)=>new(CatalogKey(article),Version(article),
        ArticleFields.All.ToDictionary(field=>field.Name,field=>article.Value(field.Name),StringComparer.Ordinal),Templates(article.LocalFields));
    public const string LegacyKeyPrefix="legacy:";
    public static string CatalogKey(ArticleRecord article)=>article.Ekn??LegacyKeyPrefix+article.Code;
    public static ArticleRecord Validate(ManualArticleDraft draft) {
        if(draft.Fields is null||draft.Fields.Count>ArticleFields.All.Length+1||draft.Fields.Keys.Any(key=>key!="ProductCode"&&!ArticleFields.All.Any(f=>f.Name==key)))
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
                if(field.Type=="ean"&&!ValidEan(text))throw new ArgumentException("Проверьте 13 цифр и контрольную цифру в поле: "+field.Caption+".");
                if(field.Name=="QRErrorCorrection"&&text is not ("L" or "M" or "Q" or "H"))throw new ArgumentException("Защита QR: выберите L, M, Q или H.");
            }
            result[field.Name]=text;
        }
        ArticleProductionRepository.RequireEkn(result["ProductEKN"]!);
        var local=ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal).Add(ArticleFields.ManualOriginKey,"1");
        var article=new ArticleRecord(result.ToImmutable(),WithTemplates(local,draft.Templates),DateTimeOffset.UtcNow);
        _=article.Product(requireBatch:false);return article;
    }
    private static bool ValidEan(string value) {
        if(value.Length!=13||value.Any(c=>c is <'0' or >'9'))return false;
        int sum=0;for(int i=0;i<12;i++)sum+=(value[i]-'0')*(i%2==0?1:3);
        return (10-sum%10)%10==value[12]-'0';
    }
}
