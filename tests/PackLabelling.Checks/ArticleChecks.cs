using System.Collections.Immutable;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class ArticleChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static ArticleRecord Example(string code="00001234")=>new(new Dictionary<string,string?> {
        ["ProductCode"]=code,["BatchNumber"]="42",["BatchDate"]="2026-10-16",["ProductCategory"]="ТЕСТ",["ProductMark"]="МАРКА",["ProductType"]="ТИП",
        ["QREnabled"]="1",["QRSiteAddress"]="test.invalid",["QRManufacturer"]="00",["EANCodeSingle"]="4601234567893",["EANCodeGroup"]="0000000000000",
        ["Standart"]="ТУ ТЕСТ",["RollDimensions"]="1 x 10",["Mass1sqm"]="4,0",["StandartNotify"]=null
    }.ToImmutableSortedDictionary(StringComparer.Ordinal),ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal),DateTimeOffset.UtcNow);
    public static async Task RefreshAndOffline() {
        var source=new Source();var local=new Store();var state=new RuntimeState(new());
        var options=new EquipmentOptions{ErpArticles=new(){Enabled=true,QrPattern="{ProductCode}/{BatchNumber}/{UnitKind}/{UnitNumber}"}};
        var jobs=new SimulationRepository();var repository=new ArticleProductionRepository(jobs,local,source,options,state);
        await repository.GetProductAsync("00001234",default);
        Check(local.Current!.Code=="00001234"&&!state.Snapshot().Article!.Offline,"Online selection was not cached.");
        var unit=await repository.GetUnitAsync(UnitKind.Roll,"000001",default);
        var old=await jobs.GetOrCreateJobAsync("old",MarkerId.Roll,unit,default);
        source.Current=source.Current with{Fields=source.Current.Fields.SetItem("Mass1sqm","5,0").SetItem("StandartNotify",null),CachedUtc=DateTimeOffset.UtcNow};
        await repository.GetProductAsync("00001234",default);
        Check(source.Calls==2 && local.Current.Value("Mass1sqm")=="5,0","Repeated online selection skipped the ERP refresh.");
        Check(old.Unit.LabelFields!["Масса1квм"]=="4,0","Refreshing an article changed a frozen print job.");
        var timestamp=local.Current.CachedUtc;source.Offline=true;
        await repository.GetProductAsync("00001234",default);
        var offline=await repository.GetUnitAsync(UnitKind.Roll,"000002",default);
        Check(offline.LabelFields!["Масса1квм"]=="5,0" && offline.LabelFields["УникКод"]=="00001234/42/Roll/000002" && state.Snapshot().Article!.Offline,"Offline unit does not use the selected cached article.");
        Check(local.Current.CachedUtc==timestamp,"Offline selection extended cache validity.");
        bool failed=false;try{await repository.GetProductAsync("missing",default);}catch(ReferenceDataUnavailableException){failed=true;}Check(failed,"Unknown offline article was accepted.");
        source.Offline=false;source.Missing=true;failed=false;
        try{await repository.GetProductAsync("00001234",default);}catch(KeyNotFoundException){failed=true;}Check(failed,"An ERP deletion fell back to stale data.");
        source.Missing=false;source.Duplicate=true;failed=false;
        try{await repository.GetProductAsync("00001234",default);}catch(InvalidDataException){failed=true;}Check(failed,"Duplicate ERP article was ignored.");
        source.Duplicate=false;source.Offline=true;local.Current=local.Current with{CachedUtc=DateTimeOffset.UtcNow.AddHours(-49)};failed=false;
        try{await repository.GetProductAsync("00001234",default);}catch(ReferenceDataUnavailableException){failed=true;}Check(failed,"Expired article was accepted offline.");
    }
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
