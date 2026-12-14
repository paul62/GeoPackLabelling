using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record ArticleRecord(ImmutableSortedDictionary<string,string?> Fields,
    ImmutableSortedDictionary<string,string> LocalFields,DateTimeOffset CachedUtc) {
    public DateTime? BatchTimeLocal {get;init;}
    public string Code=>Ekn??LegacyCode??throw new InvalidDataException("Не заполнен EKN.");
    public string? LegacyCode=>Fields.GetValueOrDefault("ProductCode");
    public string? Ekn=>Value("ProductEKN")?.Trim() is {Length:>0} ekn?ekn:null;
    public string? Value(string name)=>Fields.GetValueOrDefault(name);
    public bool IsManual=>LocalFields.GetValueOrDefault(ArticleFields.ManualOriginKey)=="1";
    public (int Number,DateOnly Date)? Batch()=>int.TryParse(Value("BatchNumber"),NumberStyles.Integer,CultureInfo.InvariantCulture,out int number)&&
        DateOnly.TryParseExact(Value("BatchDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&date!=DateOnly.MinValue
        ?(number,date):null;
    public ProductData Product(bool requireBatch=true) {
        string name=string.Join(" ",new[]{Value("ProductCategory"),Value("ProductMark"),Value("ProductType")}.Where(v=>!string.IsNullOrWhiteSpace(v)));
        if(string.IsNullOrWhiteSpace(name))throw new ReferenceDataUnavailableException("Заполните наименование артикула.");
        var batch=Batch();
        if(requireBatch&&batch is null)throw new ReferenceDataUnavailableException("Для артикула требуется номер и дата партии.");
        return new(Code,name,batch?.Number.ToString(CultureInfo.InvariantCulture)??"",batch?.Date??DateOnly.MinValue);
    }
}
public interface ILocalArticleCatalog {
    Task<ArticleTablePage> ListArticlesAsync(int offset,int pageSize,CancellationToken ct);
}
public interface ILocalBatchCatalog {
    Task<(PrintHistoryRow[] Rows,long RollCount)> ListBatchProductsAsync(long id,int offset,int pageSize,CancellationToken ct);
    Task<BatchTablePage> ListBatchesAsync(int offset,int pageSize,CancellationToken ct,long? focusId=null);
    Task<BatchRegistration> AddBatchAsync(string ekn,int number,DateOnly date,ArticleRecord? articleToImport,CancellationToken ct);
    Task<bool> DeleteEmptyBatchAsync(long id,CancellationToken ct);
}
public interface IArticleStore {
    Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct);
    Task<ArticleRecord?> ReadArticleByEknAsync(string ekn,CancellationToken ct)=>Task.FromResult<ArticleRecord?>(null);
    Task StoreArticleAsync(ArticleRecord article,CancellationToken ct);
}
public interface IErpArticleSource {Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct);}
public interface ICurrentErpArticleSource {Task<ArticleRecord?> ReadCurrentArticleAsync(CancellationToken ct);}
public sealed class ErpUnavailableException(string message,Exception? inner=null) : IOException(message,inner);
public sealed class ErpArticleOptions {
    public bool Enabled {get;set;}
    public string TableName {get;set;}="dbo.BF_LabelData";
    public string RollTemplateColumn {get;set;}="LabelTemplate";
    public string QrPattern {get;set;}="";
    public OfflineQrOptions OfflineQr {get;set;}=new();
    public Dictionary<string,string> UnitBindings {get;set;}=[];
    public Dictionary<string,ArticleTemplate> Templates {get;set;}=[];
}
public sealed class ArticleTemplate {
    public string RollMxl {get;set;}="";
    public string RollProfile {get;set;}="";
    public string PalletMxl {get;set;}="";
    public string PalletProfile {get;set;}="";
}

// Every selection attempts an ERP read. Only an unavailable connection permits fallback.
public sealed class ArticleProductionRepository(IProductionRepository jobs,IArticleStore local,IErpArticleSource remote,
    EquipmentOptions options,RuntimeState state,TimeProvider? timeProvider=null) : IProductionRepository {
    private ArticleRecord? _selected;
    private bool _offline;
    public static bool ValidEkn(string ekn)=>ekn.Length is >=6 and <=ArticleFields.EknMaxLength&&
        !ekn.All(c=>c=='0')&&!ekn.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c));
    public static void RequireEkn(string ekn) {
        if(!ValidEkn(ekn))throw new ArgumentException("Некорректный EKN. Нужны 6–8 символов. Код из одних нулей запрещён.");
    }
    public static void RequireStoredEkn(string ekn) {
        if(ekn.Length is <1 or >ArticleFields.EknMaxLength)throw new ArgumentException("Некорректный EKN сохранённого артикула.");
    }
    public async Task<ProductData?> ReadCurrentErpBatchAsync(CancellationToken ct) {
        if(!options.ErpArticles.Enabled||remote is not ICurrentErpArticleSource current)
            throw new InvalidOperationException("Удалённая БД не настроена.");
        var article=await current.ReadCurrentArticleAsync(ct);
        return article?.Product(requireBatch:false);
    }
    public async Task<BatchRegistration> AddLocalBatchAsync(string ekn,int number,DateOnly date,CancellationToken ct) {
        RequireEkn(ekn);
        if(number<1||date==DateOnly.MinValue)throw new ArgumentException("Укажите номер и дату партии.");
        if(local is not ILocalBatchCatalog batches)throw new InvalidOperationException("Таблица партий недоступна.");
        try {
            return await batches.AddBatchAsync(ekn,number,date,null,ct);
        } catch(KeyNotFoundException) when(options.ErpArticles.Enabled) {
            var article=await remote.ReadArticleAsync(ekn,ct)??throw new KeyNotFoundException("Артикул с EKN "+ekn+" не найден.");
            return await batches.AddBatchAsync(ekn,number,date,article,ct);
        }
    }
    // Batch changes always query ERP. Reading a candidate never changes the selected article.
    public async Task<ArticleRecord> ReadRemoteArticleAsync(string code,CancellationToken ct) {
        RequireEkn(code);
        var article=await remote.ReadArticleAsync(code,ct)??throw new KeyNotFoundException("В 1С нет текущей продукции с EKN "+code+". Создайте или смените партию в 1С и повторите чтение.");
        if(article.Ekn!=code)throw new InvalidDataException("1С вернула другой EKN.");
        _=article.Product();return article;
    }
    public Task<ArticleRecord> ReadCurrentBatchCandidateAsync(BatchChangeRequest request,CancellationToken ct)=>
        ReadCurrentBatchCandidateAsync(request.LineProductCode,ct,matchLine:true);
    private async Task<ArticleRecord> ReadCurrentBatchCandidateAsync(string ekn,CancellationToken ct,bool matchLine=false) {
        const string change="Создайте или смените партию в 1С.";
        if(!options.ErpArticles.Enabled)throw new ErpUnavailableException("Источник 1С не настроен.");
        var article=matchLine?await remote.ReadArticleAsync(ekn,ct):
            await (remote as ICurrentErpArticleSource??throw new InvalidOperationException("Источник 1С не настроен.")).ReadCurrentArticleAsync(ct);
        if(article is null||article.Ekn!=ekn||article.Batch() is not {Number:>0} batch)
            throw new InvalidOperationException($"EKN {ekn}. {change}");
        var policy=options.BatchPolicy;
        var shift=policy.Shift(state.Clock.GetUtcNow());
        bool matchesShift=article.BatchTimeLocal is {} timestamp
            ?DateOnly.FromDateTime(timestamp)==batch.Date&&policy.ShiftAtLocal(timestamp).Key==shift.Key
            :batch.Date==DateOnly.FromDateTime(shift.StartLocal);
        if(!matchesShift)
            throw new InvalidOperationException("Партия вне смены. "+change);
        var previous=await local.ReadArticleAsync(ekn,ct);
        return previous is null?article:article with{LocalFields=previous.LocalFields};
    }
    public async Task<(ArticleRecord Article,bool Offline)> ReadBatchCandidateAsync(string code,CancellationToken ct,BatchChangeRequest? currentRequest=null) {
        RequireEkn(code);
        if(state.Batches is null)return (currentRequest is null?await ReadRemoteArticleAsync(code,ct):await ReadCurrentBatchCandidateAsync(currentRequest,ct),false);
        if(local is IArticleBatchStore history&&await history.ReadActiveArticleAsync(ct) is {} lastActive)state.Batches.ObserveHistory(lastActive);
        try {
            if(!options.ErpArticles.Enabled)throw new ErpUnavailableException("Работа без удалённой 1С.");
            if(currentRequest is not null)return (await ReadCurrentBatchCandidateAsync(currentRequest,ct),false);
            var article=await ReadRemoteArticleAsync(code,ct);
            var previous=await local.ReadArticleAsync(code,ct);
            // Retain station confirmation metadata, never stale ERP fields.
            return (previous is null?article:article with{LocalFields=previous.LocalFields},false);
        } catch(ErpUnavailableException) {
            var article=await local.ReadArticleAsync(code,ct)??throw new ReferenceDataUnavailableException("Нет локального артикула "+code+".");
            RequireFresh(article);_=article.Product(requireBatch:!state.Batches.AllowOfflineEntry);return (article,true);
        }
    }
    public async Task<ArticleRecord> ConfirmBatchAsync(BatchProductCandidate candidate,ArticleRecord original,string? number,DateOnly? date,CancellationToken ct) {
        var batches=state.Batches??throw new InvalidOperationException("Контроль смены партии не настроен.");
        bool edited=number is not null||date is not null;
        if(edited&&(!candidate.Offline||!batches.AllowOfflineEntry))throw new InvalidOperationException("Ручной ввод партии разрешён только в автономном режиме настройкой администратора.");
        if(edited&&(number is null||date is null))throw new ArgumentException("Укажите номер и дату партии вместе.");
        var product=edited?BatchCoordinator.WithBatch(original,number!,date!.Value).Product():
            candidate.Product.BatchDate==DateOnly.MinValue?original.Product():candidate.Product;
        var stamp=batches.CreateConfirmation(candidate.Request,original,product,candidate.Offline);
        if(local is not IArticleBatchStore store)throw new InvalidOperationException("Локальная база не поддерживает сохранение подтверждённой партии.");
        var cached=await store.SaveBatchConfirmationAsync(original,stamp,ct,replaceSource:!candidate.Offline);batches.RequireCurrent(candidate.Request);
        return BatchCoordinator.WithBatch(cached,product.Batch,product.BatchDate);
    }
    public async Task<ArticleRecord> SelectManualBatchAsync(string ekn,int number,DateOnly date,bool fromErp,CancellationToken ct) {
        RequireStoredEkn(ekn);
        if(number<1||date==DateOnly.MinValue)throw new ArgumentException("Укажите номер и дату партии.");
        if(local is not IArticleBatchStore store)
            throw new InvalidOperationException("Таблица партий недоступна.");
        var batches=state.Batches??new BatchCoordinator(options,state);
        string shiftKey=batches.Current.Key;
        if(await store.ReadActiveArticleAsync(ct) is {} lastActive)batches.ObserveHistory(lastActive);
        var original=fromErp?await ReadCurrentBatchCandidateAsync(ekn,ct):
            await local.ReadArticleAsync(ekn,ct)??throw new InvalidOperationException("Артикул отсутствует в локальной базе.");
        if(fromErp&&original.Batch()!=(number,date))
            throw new InvalidOperationException("Партия в 1С изменилась. Выберите её заново.");
        var product=BatchCoordinator.WithBatch(original,number.ToString(CultureInfo.InvariantCulture),date).Product();
        var confirmation=batches.CreateConfirmation(shiftKey,original,product,manual:!fromErp);
        return await store.SaveBatchConfirmationAsync(original,confirmation,ct,replaceSource:fromErp,existingBatchOnly:!fromErp);
    }
    public async Task<ArticleRecord> CacheRemoteArticleAsync(ArticleRecord article,CancellationToken ct) {
        await local.StoreArticleAsync(article,ct);
        var cached=await local.ReadArticleAsync(article.Code,ct)??throw new IOException("Артикул не сохранён в локальной SQL БД.");
        if(!cached.Fields.Remove("ProductCode").SequenceEqual(article.Fields.Remove("ProductCode")))throw new InvalidDataException("Данные артикула изменились во время сохранения. Повторите поиск.");
        return cached;
    }
    public void ClearSelectedArticle(){_selected=null;state.Batches?.ClearSelection();}
    public async Task RefreshSelectedTemplatesAsync(string code,CancellationToken ct) {
        if(_selected?.Code!=code)return;
        var saved=await local.ReadArticleAsync(code,ct);
        if(saved is null||_selected is not {} selected||selected.Code!=code)return;
        _selected=selected with{LocalFields=ManualArticles.WithTemplates(selected.LocalFields,ManualArticles.Templates(saved.LocalFields))};
        state.Article(new(code,_offline,saved.CachedUtc),ManualArticles.Templates(saved.LocalFields));
    }
    public void SelectArticle(ArticleRecord article,bool offline=false,bool snapshot=false) {
        state.Batches?.ObserveSelection(article);
        _selected=article;_offline=offline;state.Article(new(article.Code,offline,article.CachedUtc),ManualArticles.Templates(article.LocalFields));
        state.Log("Артикул",snapshot?article.Code+" — восстановлен подтверждённый локальный снимок партии.":offline?article.Code+" — выбран из локальной базы.":article.Code+" — прочитан из 1С и обновлён локально.",snapshot?"Локальный снимок":offline?"Автономно":"1С");
    }
    public async Task<ProductData> GetProductAsync(string code,CancellationToken ct) {
        RequireEkn(code);
        var manual=await local.ReadArticleAsync(code,ct);
        if(state.Batches is {} historyCoordinator&&local is IArticleBatchStore history&&await history.ReadActiveArticleAsync(ct) is {} lastActive)historyCoordinator.ObserveHistory(lastActive);
        // A confirmed local row is the active production snapshot. ERP is queried only
        // by the explicit change/confirmation flow, never by an automatic refresh.
        if(manual is not null&&state.Batches is {} coordinator&&coordinator.Read(manual) is not null) {
            var active=coordinator.ApplyStoredManualBatch(manual);SelectArticle(active,coordinator.Read(active)!.Manual,snapshot:true);return active.Product();
        }
        if(manual?.IsManual==true) {
            if(state.Batches is {} batches)manual=batches.ApplyStoredManualBatch(manual);
            state.Batches?.ObserveSelection(manual);
            var manualProduct=manual.Product();_selected=manual;_offline=true;state.Article(new(manual.Code,true,manual.CachedUtc),ManualArticles.Templates(manual.LocalFields));
            state.Log("Артикул",manual.Code+" — выбран артикул, созданный вручную.","Локально");return manualProduct;
        }
        if(!options.ErpArticles.Enabled){if(manual is not null){RequireFresh(manual);if(state.Batches is {} batches)manual=batches.ApplyStoredManualBatch(manual);SelectArticle(manual,true);return manual.Product();}_selected=null;return await jobs.GetProductAsync(code,ct);}
        ArticleRecord article;bool offline=false;
        try {
            article=await ReadRemoteArticleAsync(code,ct);
            // A successful selection is acknowledged only after the new row is durable locally.
            article=await CacheRemoteArticleAsync(article,ct);
        } catch(ErpUnavailableException) {
            offline=true;
            article=await local.ReadArticleAsync(code,ct)??throw new ReferenceDataUnavailableException("Нет связи с 1С, а артикул ещё не сохранён локально: "+code);
            RequireFresh(article);
            if(state.Batches is {} batches)article=batches.ApplyStoredManualBatch(article);
        }
        var product=article.Product();SelectArticle(article,offline);
        return product;
    }
    private void RequireFresh(ArticleRecord article) {
        if(article.IsManual)return;
        if(DateTimeOffset.UtcNow-article.CachedUtc>TimeSpan.FromHours(options.CacheMaxAgeHours))
            throw new ReferenceDataUnavailableException("Сохранённый артикул устарел. Требуется обновление из 1С: "+article.Code);
    }
    public async Task TryRestoreConfirmedProductAsync(string? code,CancellationToken ct) {
        var batches=state.Batches;
        if(batches is null||code is not null&&(!ValidEkn(code)||!state.NeedsConfirmedProductRestore(code)))return;
        var original=local is IArticleBatchStore history?await history.ReadActiveArticleAsync(ct):null;if(original is null)return;
        batches.ObserveHistory(original);if(code is not null&&original.Ekn!=code)return;
        var active=batches.ApplyStoredManualBatch(original);var stamp=batches.Read(active);
        if(stamp is null||stamp.ShiftKey!=batches.Current.Key||stamp.Product!=active.Product()||stamp.SourceHash!=BatchCoordinator.Fingerprint(active))return;
        state.TryRestoreConfirmedProduct(active.Product(),()=>SelectArticle(active,stamp.Manual,snapshot:true));
    }
    public async Task<UnitData> GetUnitAsync(UnitKind kind,string number,CancellationToken ct) {
        if(_selected is null&&!options.ErpArticles.Enabled) {
            var cached=await jobs.GetUnitAsync(kind,number,ct);
            if(cached.LabelFields is not {} saved || !QrEnabled(saved.GetValueOrDefault("QREnabled")))return LogisticsCode.Bind(cached,options.Logistics);
            var frozen=saved.ToBuilder();frozen["УникКод"]=OfflineQrCode.Generate(saved.GetValueOrDefault("QRSiteAddress"),saved.GetValueOrDefault("QRManufacturer"),(timeProvider??TimeProvider.System).GetUtcNow(),options.ErpArticles.OfflineQr);
            QrRules.BindVariablePart(frozen);
            return LogisticsCode.Bind(cached with{LabelFields=frozen.ToImmutable()},options.Logistics);
        }
        ct.ThrowIfCancellationRequested();var article=_selected??throw new ReferenceDataUnavailableException("Сначала выберите артикул.");
        if(state.Batches?.AdmissionReason(article.Product()) is not null||state.Batches is null)RequireFresh(article);
        if(string.IsNullOrWhiteSpace(number)||number.Length>64)throw new ArgumentException("Не задан номер изделия.");
        var fields=ImmutableSortedDictionary.CreateBuilder<string,string>(StringComparer.Ordinal);
        foreach(var pair in article.Fields)if(pair.Value is not null)fields[pair.Key]=pair.Value;
        foreach(var marker in Enum.GetValues<MarkerId>().Where(m=>(m==MarkerId.Roll)==(kind==UnitKind.Roll)))
            fields=state.FreezeArticleLayout(marker,article.Code,fields.ToImmutable()).ToBuilder();
        fields.TryAdd("ProductCode",article.Code); // Existing label profiles can still bind the old field name.
        foreach(var pair in article.LocalFields)if(!pair.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)&&!article.Fields.ContainsKey(pair.Key))fields[pair.Key]=pair.Value;
        void Bind(string target,string source){if(article.Value(source) is {} value)fields[target]=value;}
        Bind("НормативныйДокумент","Standart");Bind("РазмерРулона","RollDimensions");Bind("Масса1квм","Mass1sqm");
        Bind("EAN13",kind==UnitKind.Roll?"EANCodeSingle":"EANCodeGroup");
        fields.Remove("УникКод");fields["UnitNumber"]=number;fields["UnitKind"]=kind.ToString();
        string pattern=options.ErpArticles.QrPattern;
        bool qrEnabled=QrEnabled(article.Value("QREnabled"));
        var databases=state.Snapshot().Databases;
        if(qrEnabled && (_offline||state.Batches is not null&&(databases?.ArticleSourceConnected??databases?.RemoteConnected)!=true)) {
            fields["УникКод"]=OfflineQrCode.Generate(article.Value("QRSiteAddress"),article.Value("QRManufacturer"),(timeProvider??TimeProvider.System).GetUtcNow(),options.ErpArticles.OfflineQr);
        } else if(qrEnabled && !string.IsNullOrWhiteSpace(pattern)) {
            fields["УникКод"]=Regex.Replace(pattern,@"\{([A-Za-z0-9_]+)\}",m=>m.Groups[1].Value switch {
                "UnitNumber"=>number,"UnitKind"=>kind.ToString(),
                var key=>article.Value(key)??throw new InvalidDataException("Не заполнено поле QR: "+key)
            });
        }
        if(qrEnabled&&fields.TryGetValue("УникКод",out var generatedQr))QrRules.Validate(generatedQr);
        QrRules.BindVariablePart(fields);
        decimal length=0;int count=0;
        foreach(var binding in options.ErpArticles.UnitBindings) {
            if(!fields.TryGetValue(binding.Value,out var value))throw new InvalidDataException("Нет параметра изделия: "+binding.Value);
            if(binding.Key=="LengthMetres" && decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out var l) && l>0)length=l;
            else if(binding.Key=="RollCount" && int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>0)count=n;
            else throw new InvalidDataException("Неверная привязка параметра изделия: "+binding.Key);
        }
        return LogisticsCode.Bind(new UnitData(kind,number,article.Product(),length,count){LabelFields=fields.ToImmutable()},options.Logistics);
    }
    private static bool QrEnabled(string? value)=>value is "1" || string.Equals(value,"true",StringComparison.OrdinalIgnoreCase);
    public Task<UnitData?> ReadFrozenPalletAsync(string number,string productCode,CancellationToken ct)=>jobs.ReadFrozenPalletAsync(number,productCode,ct);
    public Task<RequestRecord?> ReadRequestAsync(string key,CancellationToken ct)=>jobs.ReadRequestAsync(key,ct);
    public Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct,string? unitIdentity=null)=>jobs.AcceptRequestAsync(key,ct,unitIdentity);
    public Task<bool> TryStartRequestAsync(string key,CancellationToken ct)=>jobs.TryStartRequestAsync(key,ct);
    public Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct)=>jobs.SetRequestStageAsync(key,stage,ct);
    public Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct)=>jobs.GetOrCreateJobAsync(key,marker,unit,ct);
    public Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct)=>jobs.SetJobStageAsync(id,stage,error,ct);
    public Task<uint> NextSequenceAsync(CancellationToken ct)=>jobs.NextSequenceAsync(ct);
    public Task<uint> AllocateWinderCycleAsync(string offerKey,string unitIdentity,CancellationToken ct,uint expected=0)=>
        jobs.AllocateWinderCycleAsync(offerKey,unitIdentity,ct,expected);
    public Task RecoverAsync(CancellationToken ct)=>jobs.RecoverAsync(ct);
    public Task<bool> PingAsync(CancellationToken ct)=>jobs.PingAsync(ct);
    public Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct)=>jobs.ReadHistoryAsync(ct);
}


