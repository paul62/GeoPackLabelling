using System.Collections.Immutable;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
internal static class ManualArticleChecks {
    internal static ManualArticleDraft Draft(string ekn="N00001")=>new(new(){["ProductCategory"]="Ручной артикул",["ProductEKN"]=ekn,["QREnabled"]="0"});
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task ValidationAndSelection() {
        var draft=Draft();var record=ManualArticles.Validate(draft);
        Check(record.IsManual&&record.Code=="N00001"&&record.Ekn=="N00001"&&record.Batch() is null,"A manual article lost its identity or acquired a batch.");
        foreach(string ekn in new[]{"123456","A123456","00123456","АБ12-345"}) {
            var value=ManualArticles.Validate(Draft(ekn));
            Check(value.Ekn==ekn,"Validation padded or changed the entered EKN.");
        }
        foreach(var invalid in new[]{("ProductEKN","12345"),("ProductEKN","12 345"),("ProductEKN","TOO-LONG-EKN"),("BatchNumber","12"),("BatchDate","2026-11-09"),("ProductEKN",""),("ProductCategory",""),("QREnabled","2"),("EANCodeSingle","4601234567890"),("ProductMaterial",new string('X',251)),("badfield","value")}) {
            var values=new Dictionary<string,string?>(draft.Fields){[invalid.Item1]=invalid.Item2};bool rejected=false;
            try{ManualArticles.Validate(new(values));}catch(ArgumentException){rejected=true;}Check(rejected,"Invalid manual article field accepted: "+invalid.Item1);
        }
        foreach(bool erp in new[]{false,true}) {
            var historical=BatchCoordinator.WithBatch(record,"12",new(2026,11,9));
            var store=new Store(historical with{CachedUtc=DateTimeOffset.UtcNow.AddYears(-1)});var source=new Remote();var state=new RuntimeState(new());
            var repository=new ArticleProductionRepository(new SimulationRepository(),store,source,new(){ErpArticles=new(){Enabled=erp}},state);
            var product=await repository.GetProductAsync(record.Code,default);var unit=await repository.GetUnitAsync(UnitKind.Roll,"000123",default);
            Check(product.Code==record.Code&&unit.Product.Name=="Ручной артикул"&&source.Calls==0,"Manual selection queried ERP or failed with ERP disabled.");
            Check(!unit.LabelFields!.ContainsKey(ArticleFields.ManualOriginKey),"Internal origin marker leaked into label fields.");
        }
    }
    private sealed class Store(ArticleRecord record):IArticleStore {
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct)=>Task.FromResult<ArticleRecord?>(record.Code==code?record:null);
        public Task StoreArticleAsync(ArticleRecord value,CancellationToken ct)=>throw new Exception("Manual selection attempted to replace the row.");
    }
    private sealed class Remote:IErpArticleSource {
        public int Calls;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){Calls++;throw new ErpUnavailableException("Should not read ERP for manual article.");}
    }
}
