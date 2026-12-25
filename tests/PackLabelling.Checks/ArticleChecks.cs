using System.Collections.Immutable;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class ArticleChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static ArticleRecord Example(string code="001234")=>new(new Dictionary<string,string?> {
        ["ProductCode"]="PC"+code,["ProductEKN"]=code,["BatchNumber"]="42",["BatchDate"]="2026-10-16",["ProductCategory"]="ТЕСТ",["ProductMark"]="МАРКА",["ProductType"]="ТИП",
        ["QREnabled"]="1",["QRSiteAddress"]="test.invalid",["QRManufacturer"]="00",["EANCodeSingle"]="4601234567893",["EANCodeGroup"]="0000000000000",
        ["Standart"]="ТУ ТЕСТ",["RollDimensions"]="1 x 10",["Mass1sqm"]="4,0",["StandartNotify"]=null
    }.ToImmutableSortedDictionary(StringComparer.Ordinal),ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal),DateTimeOffset.UtcNow);
    public static async Task RefreshAndOffline() {
        var source=new Source();var local=new Store();var state=new RuntimeState(new());
        var options=new EquipmentOptions{ErpArticles=new(){Enabled=true,OfflineQr=new(){QRRandomLength=4}}};
        var jobs=new SimulationRepository();var repository=new ArticleProductionRepository(jobs,local,source,options,state);
        await repository.GetProductAsync("001234",default);
        Check(local.Current!.Code=="001234"&&!state.Snapshot().Article!.Offline,"Online selection was not cached.");
        var unit=await repository.GetUnitAsync(UnitKind.Roll,"000001",default);
        var old=await jobs.GetOrCreateJobAsync("old",MarkerId.Roll,unit,default);
        source.Current=source.Current with{Fields=source.Current.Fields.SetItem("Mass1sqm","5,0").SetItem("StandartNotify",null),CachedUtc=DateTimeOffset.UtcNow};
        await repository.GetProductAsync("001234",default);
        Check(source.Calls==2 && local.Current.Value("Mass1sqm")=="5,0","Repeated online selection skipped the ERP refresh.");
        Check(old.Unit.LabelFields!["Масса1квм"]=="4,0","Refreshing an article changed a frozen print job.");
        var timestamp=local.Current.CachedUtc;source.Offline=true;
        await repository.GetProductAsync("001234",default);
        var offline=await repository.GetUnitAsync(UnitKind.Roll,"000002",default);
        Check(offline.LabelFields!["Масса1квм"]=="5,0" && offline.LabelFields["УникКод"].StartsWith("test.invalid00",StringComparison.Ordinal) && offline.LabelFields["УникКод"].Length==27 && state.Snapshot().Article!.Offline,"Offline unit does not use the selected cached article.");
        Check(local.Current.CachedUtc==timestamp,"Offline selection extended cache validity.");
        bool failed=false;try{await repository.GetProductAsync("absent",default);}catch(ReferenceDataUnavailableException){failed=true;}Check(failed,"Unknown offline article was accepted.");
        source.Offline=false;source.Missing=true;failed=false;
        try{await repository.GetProductAsync("001234",default);}catch(KeyNotFoundException){failed=true;}Check(failed,"An ERP deletion fell back to stale data.");
        source.Missing=false;source.Duplicate=true;failed=false;
        try{await repository.GetProductAsync("001234",default);}catch(InvalidDataException){failed=true;}Check(failed,"Duplicate ERP article was ignored.");
        source.Duplicate=false;source.Offline=true;local.Current=local.Current with{CachedUtc=DateTimeOffset.UtcNow.AddHours(-49)};failed=false;
        try{await repository.GetProductAsync("001234",default);}catch(ReferenceDataUnavailableException){failed=true;}Check(failed,"Expired article was accepted offline.");
    }
    public static async Task QrAlgorithm() {
        var legacy=System.Text.Json.JsonSerializer.Deserialize<ErpArticleOptions>("""{"qrPattern":"obsolete","enabled":true}""",WireJson.Options);
        Check(legacy?.Enabled==true&&!System.Text.Json.JsonSerializer.Serialize(legacy,WireJson.Options).Contains("obsolete"),"Legacy QR setting was retained or broke settings.");
        var time=new DateTimeOffset(2020,2,25,12,23,15,TimeSpan.Zero).AddMilliseconds(693);
        var settings=new OfflineQrOptions{QRRandomLength=12};
        Check(OfflineQrCode.Unique(time,settings)=="fa1VITz","The published UTC/base62 vector differs.");
        Check(OfflineQrCode.Unique(time.ToOffset(TimeSpan.FromHours(3)),settings)=="fa1VITz","Local timezone changed QR.");
        Check(OfflineQrCode.Unique(time.AddTicks(9999),settings)=="fa1VITz","Fractional milliseconds were rounded up.");
        Check(OfflineQrCode.Unique(OfflineQrCode.Epoch,settings)=="0000000","Epoch was not padded with alphabet[0].");
        settings.QRAlphabet="ba";settings.QRUniqueLength=4;
        Check(OfflineQrCode.Unique(OfflineQrCode.Epoch.AddMilliseconds(2),settings)=="bbab","Alphabet ordering or non-digit zero was ignored.");
        void Reject(Action action){bool failed=false;try{action();}catch(Exception e) when(e is ArgumentException or InvalidDataException){failed=true;}Check(failed,"Invalid QR inputs were accepted.");}
        Reject(()=>OfflineQrCode.Unique(time,settings));
        Reject(()=>OfflineQrCode.Unique(OfflineQrCode.Epoch.AddTicks(-1),settings));
        settings.QRAlphabet="aa";Reject(()=>settings.Validate());
        settings=new(){QRRandomLength=12};
        for(int i=0;i<32;i++) {
            string qr=OfflineQrCode.Generate("https://x/","A1",time,settings);
            Check(qr.StartsWith("https://x/A1fa1VITz",StringComparison.Ordinal)&&qr.Length==27&&qr[^8..].All(settings.QRAlphabet.Contains),"QR segments, random length or alphabet differ.");
        }
        Reject(()=>OfflineQrCode.Generate("","A1",time,settings));
        settings.QRRandomLength=0;Check(OfflineQrCode.Generate("x","A1",time,settings).Length==27,"Legacy random length affected generation.");Reject(()=>OfflineQrCode.Generate(new string('x',20),"A1",time,settings));
        var source=new Source();source.Current=source.Current with{Fields=source.Current.Fields.SetItem("PalletNotify",new string('X',13))};var store=new Store();var jobs=new SimulationRepository();
        var options=new EquipmentOptions{ErpArticles=new(){Enabled=true,OfflineQr=settings}};
        var repository=new ArticleProductionRepository(jobs,store,source,options,new RuntimeState(new()),new FixedTime(time));
        await repository.GetProductAsync("001234",default);
        var online=await repository.GetUnitAsync(UnitKind.Roll,"1",default);
        foreach(int size in new[]{26,28}){Reject(()=>QrRules.Validate(new string('X',size)));}QrRules.Validate(new string('X',27));
        Check(online.LabelFields!["УникКод"].StartsWith("test.invalid00fa1VITz",StringComparison.Ordinal)&&online.LabelFields["УникКод"].Length==27,"Online QR must use the shared timestamp generator.");
        source.Offline=true;await repository.GetProductAsync("001234",default);
        var offline=await repository.GetUnitAsync(UnitKind.Roll,"2",default);
        Check(offline.LabelFields!["УникКод"].StartsWith("test.invalid00fa1VITz",StringComparison.Ordinal),"Offline ERP selection did not use timestamp QR.");
        var frozen=await repository.GetOrCreateJobAsync("qr-frozen",MarkerId.Roll,offline,default);
        var retry=await repository.GetUnitAsync(UnitKind.Roll,"2",default);
        var same=await repository.GetOrCreateJobAsync("qr-frozen",MarkerId.Roll,retry,default);
        Check(same.Unit.LabelFields!["УникКод"]==frozen.Unit.LabelFields!["УникКод"],"Retry regenerated the durable QR.");
        Check(frozen.Unit.LabelFields[QrRules.VariablePartField]==frozen.Unit.LabelFields["УникКод"]["test.invalid00".Length..]&&
            same.Unit.LabelFields[QrRules.VariablePartField]==frozen.Unit.LabelFields[QrRules.VariablePartField],"Variable QR caption was not frozen with the exact printed code.");
        options.ErpArticles.Enabled=false;await repository.GetProductAsync("001234",default);
        Check((await repository.GetUnitAsync(UnitKind.Roll,"5",default)).LabelFields!["УникКод"].StartsWith("test.invalid00fa1VITz",StringComparison.Ordinal),"ERP disabled did not select the cached article autonomously.");
        options.ErpArticles.Enabled=true;
        store.Current=store.Current! with{LocalFields=store.Current.LocalFields.Add(ArticleFields.ManualOriginKey,"1")};
        source.Offline=false;await repository.GetProductAsync("001234",default);
        var manual=await repository.GetUnitAsync(UnitKind.Pallet,"3",default);
        Check(manual.LabelFields!["УникКод"].StartsWith("test.invalid00fa1VITz",StringComparison.Ordinal),"Manual article did not use autonomous QR.");
        store.Current=store.Current with{Fields=store.Current.Fields.SetItem("QREnabled","0")};await repository.GetProductAsync("001234",default);
        Check(!(await repository.GetUnitAsync(UnitKind.Roll,"4",default)).LabelFields!.ContainsKey("УникКод"),"Disabled QR was generated.");
    }
    private sealed class FixedTime(DateTimeOffset value) : TimeProvider {public override DateTimeOffset GetUtcNow()=>value;}
    private sealed class Store : IArticleStore {
        public ArticleRecord? Current;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct)=>Task.FromResult(Current?.Code==code?Current:null);
        public Task StoreArticleAsync(ArticleRecord article,CancellationToken ct){Current=article;return Task.CompletedTask;}
    }
    private sealed class Source : IErpArticleSource {
        public ArticleRecord Current=Example();public int Calls;public bool Offline,Missing,Duplicate;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
            Calls++;if(Offline)throw new ErpUnavailableException("Injected ERP outage.");
            if(Duplicate)throw new InvalidDataException("Duplicate ERP record.");
            return Task.FromResult<ArticleRecord?>(Missing?null:Current);
        }
    }
}
