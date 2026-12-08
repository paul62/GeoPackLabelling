using System.Globalization;
using System.Text.Json;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class BatchPolicyOptions {
    public bool Enabled {get;set;}=true;
    public string DayStart {get;set;}="08:00";
    public string NightStart {get;set;}="20:00";
    public string TimeZoneId {get;set;}="Local";
    public bool AllowOfflineBatchEntry {get;set;}=true;
    public void Validate() {
        if(!TimeOnly.TryParseExact(DayStart,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)||
           !TimeOnly.TryParseExact(NightStart,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var night)||day>=night)
            throw new ArgumentException("Начало дневной и ночной смены: ЧЧ:ММ; дневная смена должна начинаться раньше ночной.");
        _=Zone();
    }
    public TimeZoneInfo Zone()=>TimeZoneId=="Local"?TimeZoneInfo.Local:TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
    public ShiftIdentity Shift(DateTimeOffset utc)=>ShiftAtLocal(TimeZoneInfo.ConvertTime(utc,Zone()).DateTime);
    public ShiftIdentity ShiftAtLocal(DateTime local) {
        var day=TimeOnly.ParseExact(DayStart,"HH:mm",CultureInfo.InvariantCulture);var night=TimeOnly.ParseExact(NightStart,"HH:mm",CultureInfo.InvariantCulture);
        DateTime start;string name;
        if(local.TimeOfDay>=night.ToTimeSpan()){start=local.Date+night.ToTimeSpan();name="Ночная";}
        else if(local.TimeOfDay>=day.ToTimeSpan()){start=local.Date+day.ToTimeSpan();name="Дневная";}
        else {start=local.Date.AddDays(-1)+night.ToTimeSpan();name="Ночная";}
        return new(start.ToString("yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture)+"/"+TimeZoneId,start,name);
    }
}
public sealed record ShiftIdentity(string Key,DateTime StartLocal,string Name);
public sealed record BatchConfirmation(int Version,string StationId,string ShiftKey,DateTime ShiftStartLocal,ProductData Product,bool Manual,DateTimeOffset ConfirmedUtc,string SourceHash,string? ProductEkn=null);
public interface IArticleBatchStore {
    Task<ArticleRecord?> ReadActiveArticleAsync(CancellationToken ct);
    Task<ArticleRecord> SaveBatchConfirmationAsync(ArticleRecord expected,BatchConfirmation confirmation,CancellationToken ct,bool replaceSource=false,bool existingBatchOnly=false);
}

public sealed class BatchCoordinator {
    public const string MetadataKey="__packlabelling_batch";
    public const string ActiveKey="__packlabelling_active";
    public static string Serialize(BatchConfirmation value)=>JsonSerializer.Serialize(value,new JsonSerializerOptions(WireJson.Options){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    private readonly EquipmentOptions _options;private readonly RuntimeState _state;
    private BatchConfirmation? _selected;
    private BatchConfirmation? _latest;
    public BatchCoordinator(EquipmentOptions options,RuntimeState state){_options=options;_state=state;if(options.BatchPolicy.Enabled)state.UseBatchCoordinator(this);}
    public ShiftIdentity Current=>_options.BatchPolicy.Shift(_state.Clock.GetUtcNow());
    public bool AllowOfflineEntry=>_options.BatchPolicy.AllowOfflineBatchEntry;
    public BatchConfirmation? Read(ArticleRecord article) {
        if(!article.LocalFields.TryGetValue(MetadataKey,out string? json))return null;
        var value=JsonSerializer.Deserialize<BatchConfirmation>(json,WireJson.Options)??throw new InvalidDataException("Повреждено подтверждение партии в локальной базе.");
        bool matches=value.ProductEkn is {} ekn?ekn==article.Ekn:value.Product.Code==article.Code;
        if(value.Version!=1||value.StationId!=_options.StationId||!matches)throw new InvalidDataException("Подтверждение партии относится к другой станции или артикулу.");
        return value;
    }
    public static string Fingerprint(ArticleRecord article)=>LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(new{Fields=article.Fields.Where(p=>p.Value is not null).ToArray(),LocalFields=article.LocalFields.Where(p=>!p.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)).ToArray()},WireJson.Options));
    public void ObserveHistory(ArticleRecord article) {
        var active=ApplyStoredManualBatch(article);var stamp=Read(active);var latest=Volatile.Read(ref _latest);
        if(stamp?.SourceHash==Fingerprint(active)&&(latest is null||stamp.ShiftStartLocal>latest.ShiftStartLocal))Volatile.Write(ref _latest,stamp);
    }
    public void ObserveSelection(ArticleRecord article){ObserveHistory(article);var stamp=Read(article);Volatile.Write(ref _selected,
        article.LocalFields.GetValueOrDefault(ActiveKey)=="1"&&stamp?.SourceHash==Fingerprint(article)?stamp:null);}
    internal void ClearSelection()=>Volatile.Write(ref _selected,null);
    internal bool SelectionExpired(ProductData product)=>Volatile.Read(ref _selected) is {} selected&&
        selected.Product==product&&selected.ShiftStartLocal<Current.StartLocal;
    public string? AdmissionReason(ProductData product) {
        var selected=Volatile.Read(ref _selected);var shift=Current;
        if(Volatile.Read(ref _latest) is {} latest&&latest.ShiftStartLocal>shift.StartLocal)return "Время линии переведено назад. Проверьте часы перед маркировкой.";
        if(selected is not null&&selected.Product==product&&selected.ShiftStartLocal<shift.StartLocal)return "Смените партию в 1С.";
        if(selected is null||selected.Product!=product||selected.ShiftKey!=shift.Key)return "Подтвердите новую партию: "+shift.Name.ToLowerInvariant()+" смена с "+shift.StartLocal.ToString("dd.MM HH:mm",CultureInfo.InvariantCulture)+".";
        return null;
    }
    public void RequireCurrent(BatchChangeRequest request) {
        if(request.ShiftKey!=Current.Key)throw new InvalidOperationException("Началась другая смена. Повторите поиск и подтверждение партии.");
    }
    public bool RequiresNewBatch(ArticleRecord article) {
        var stamp=Read(article);return stamp is not null&&stamp.ShiftKey!=Current.Key;
    }
    public ArticleRecord ApplyStoredManualBatch(ArticleRecord article) {
        var stamp=Read(article);return stamp is {Manual:true}?WithBatch(article,stamp.Product.Batch,stamp.Product.BatchDate):article;
    }
    public static ArticleRecord WithBatch(ArticleRecord article,string number,DateOnly date) {
        if(!int.TryParse(number,NumberStyles.None,CultureInfo.InvariantCulture,out int parsed)||parsed<1||date==DateOnly.MinValue)
            throw new ArgumentException("Укажите положительный целый номер партии и дату партии.");
        return article with{Fields=article.Fields.SetItem("BatchNumber",parsed.ToString(CultureInfo.InvariantCulture)).SetItem("BatchDate",date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))};
    }
    public BatchConfirmation CreateConfirmation(BatchChangeRequest request,ArticleRecord original,ProductData product,bool manual)=>
        CreateConfirmation(request.ShiftKey,original,product,manual);
    internal BatchConfirmation CreateConfirmation(string? shiftKey,ArticleRecord original,ProductData product,bool manual) {
        var shift=Current;
        if(shiftKey!=shift.Key)throw new InvalidOperationException("Началась другая смена. Повторите выбор партии.");
        var previous=Read(original);
        if(Volatile.Read(ref _latest) is {} latest&&latest.ShiftStartLocal>shift.StartLocal)throw new InvalidOperationException("Время линии переведено назад относительно последней подтверждённой смены. Исправьте часы.");
        if(previous is not null&&previous.ShiftStartLocal>shift.StartLocal)throw new InvalidOperationException("Время линии меньше времени последней подтверждённой смены. Исправьте часы.");
        if(previous is not null&&previous.ShiftKey!=shift.Key&&previous.Product.Batch==product.Batch&&previous.Product.BatchDate==product.BatchDate)
            throw new InvalidOperationException(manual?"Для новой смены задайте другую партию или дату партии.":"В 1С осталась партия предыдущей смены. Создайте или смените партию в 1С и повторите чтение.");
        return new(1,_options.StationId,shift.Key,shift.StartLocal,product,manual,_state.Clock.GetUtcNow(),Fingerprint(WithBatch(original,product.Batch,product.BatchDate)),original.Ekn);
    }
}
