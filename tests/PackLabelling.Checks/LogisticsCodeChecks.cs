using System.Collections.Immutable;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class LogisticsCodeChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static void Reject(Action action,string part="") {
        try{action();}catch(Exception e) when(e is InvalidDataException or ArgumentException){Check(e.Message.Contains(part,StringComparison.Ordinal),"Wrong logistics diagnostic: "+e.Message);return;}
        throw new Exception("Invalid logistics data was accepted.");
    }
    internal static LogisticsCodeOptions Options()=>new(){Enabled=true,
        PlantCode=new(){SourceMode="Constant",ConstantValue="7"},Gcp=new(){SourceMode="Constant",ConstantValue="123456789"},
        ExpiryDate=new(){SourceMode="Constant",ConstantValue="2027-02-28"},Quantity=new(){SourceField="Amount"},
        UnitCode=new(){SourceMode="Constant",ConstantValue="123"},ProductCode=new(){SourceMode="Constant",ConstantValue="456789"}};
    internal static UnitData Unit()=>new(UnitKind.Pallet,"000009",new("TEST0001","TEST PRODUCT","42",new(2024,2,29)),0,4)
        {LabelFields=new Dictionary<string,string>{{"Amount","250,9"}}.ToImmutableSortedDictionary(StringComparer.Ordinal)};
    public static Task NumericAndDates() {
        var options=Options();var unit=LogisticsCode.Bind(Unit(),options);var f=unit.LabelFields!;
        string[] parts=["007","240229","00042","009","123456789","270228","0000250","123","456789"];
        Check(f[LogisticsCode.PayloadField]==string.Concat(parts)&&f[LogisticsCode.PayloadField].Length==48,"Logistics segment order, date or padding differs.");
        Check(f[LogisticsCode.CaptionField]==string.Join(" ",parts)&&f[LogisticsCode.LegacyField]==f[LogisticsCode.PayloadField],"Caption or legacy raw code differs.");
        Check(LogisticsCode.Bind(Unit() with{Number="9"},options).LabelFields![LogisticsCode.PayloadField]==f[LogisticsCode.PayloadField],"PLC D6 leading zeros changed the numeric ordinal.");
        foreach(var amount in new[]{("250.01","0000250"),("250,99","0000250"),("0.9","0000000"),("9999999.9","9999999")}) {
            var candidate=Unit() with{LabelFields=Unit().LabelFields!.SetItem("Amount",amount.Item1)};
            Check(LogisticsCode.Bind(candidate,options).LabelFields![LogisticsCode.PayloadField].Substring(32,7)==amount.Item2,"Quantity was rounded, scaled or formatted with a decimal separator.");
        }
        options.ExpiryDate.ConstantValue="28.02.2027";Check(LogisticsCode.Bind(Unit(),options).LabelFields![LogisticsCode.PayloadField]==f[LogisticsCode.PayloadField],"Date source formats differ.");
        options.ExpiryDate.ConstantValue="270228";Check(LogisticsCode.Bind(Unit(),options).LabelFields![LogisticsCode.PayloadField]==f[LogisticsCode.PayloadField],"Encoded date source differs.");
        return Task.CompletedTask;
    }
    public static Task InvalidData() {
        Reject(()=>LogisticsRules.Validate(new string('1',47)),"48");Reject(()=>LogisticsRules.Validate(new string('1',49)),"48");Reject(()=>LogisticsRules.Validate(new string('1',47)+"A"),"48");
        foreach(var bad in new[]{"-1","1e3","1 000","1,234.5","1.2.3","10000000"})Reject(()=>LogisticsCode.Bind(Unit() with{LabelFields=Unit().LabelFields!.SetItem("Amount",bad)},Options()));
        Reject(()=>LogisticsCode.Bind(Unit() with{LabelFields=null},Options()),"Количество");
        foreach(var change in new Action<LogisticsCodeOptions>[] {
            o=>o.PlantCode.ConstantValue="1234",o=>o.Gcp.ConstantValue="1234567890",o=>o.UnitCode.ConstantValue="1234",o=>o.ProductCode.ConstantValue="1234567",
            o=>o.ProductCode.ConstantValue="ABC",o=>o.ExpiryDate.ConstantValue="2023-01-01",o=>o.ExpiryDate.ConstantValue="2027-02-29",o=>o.ExpiryDate.ConstantValue="1999-01-01"}) {
            var o=Options();change(o);Reject(()=>LogisticsCode.Bind(Unit(),o));
        }
        Reject(()=>LogisticsCode.Bind(Unit() with{Number="1000"},Options()),"Номер в партии");
        Reject(()=>LogisticsCode.Bind(Unit() with{Product=Unit().Product with{Batch="123456"}},Options()),"Номер партии");
        var badOptions=Options();badOptions.CaptionPattern="{Unknown}";Reject(badOptions.Validate,"Неизвестный");badOptions.CaptionPattern="{Gcp";Reject(badOptions.Validate,"скобки");
        var unchanged=Unit();Check(ReferenceEquals(LogisticsCode.Bind(unchanged,new()),unchanged),"Disabled logistics changed an existing unit.");
        var roll=Unit() with{Kind=UnitKind.Roll};Check(ReferenceEquals(LogisticsCode.Bind(roll,Options()),roll),"Pallet logistics changed a roll.");
        return Task.CompletedTask;
    }
    public static async Task SourcesAndFreeze() {
        var article=ArticleChecks.Example() with{Fields=ArticleChecks.Example().Fields.SetItem("BatchDate","2024-02-29").SetItem("BatchNumber","42").SetItem("QREnabled","0"),LocalFields=ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal).Add("Amount","250,9").Add(ArticleFields.ManualOriginKey,"1")};
        var production=new ArticleProductionRepository(new SimulationRepository(),new ArticleStore(article),new NoRemote(),new(){Logistics=Options()},new RuntimeState(new()));
        await production.GetProductAsync(article.Code,default);var produced=await production.GetUnitAsync(UnitKind.Pallet,"000009",default);
        Check(produced.LabelFields!.ContainsKey(LogisticsCode.PayloadField)&&produced.LabelFields["Amount"]=="250,9","Production path omitted logistics or changed the printed quantity.");
        Check(!(await production.GetUnitAsync(UnitKind.Roll,"9",default)).LabelFields!.ContainsKey(LogisticsCode.PayloadField),"Production path added pallet logistics to a roll.");
        var options=Options();options.CaptionPattern="{PlantCode}/{BatchNumber}/{BatchOrdinal}";
        var first=LogisticsCode.Bind(Unit() with{LabelFields=Unit().LabelFields!.Add("UnitNumber","999")},options);
        Check(first.LabelFields![LogisticsCode.CaptionField]=="007/00042/009","Caption ignored its pattern or used a stale cached ordinal.");
        var jobs=new SimulationRepository();var frozen=await jobs.GetOrCreateJobAsync("logistics-freeze",MarkerId.PalletSide1,first,default);
        options.PlantCode.ConstantValue="8";var changed=LogisticsCode.Bind(Unit(),options);var retry=await jobs.GetOrCreateJobAsync("logistics-freeze",MarkerId.PalletSide1,changed,default);
        Check(retry.Unit.LabelFields![LogisticsCode.PayloadField]==frozen.Unit.LabelFields![LogisticsCode.PayloadField]&&retry.Unit.LabelFields[LogisticsCode.CaptionField]==frozen.Unit.LabelFields[LogisticsCode.CaptionField],"A repeated job regenerated code or caption.");
        var registered=RegisteredApplicationSettings.From(new(){Logistics=Options()});var editor=new ApplicationSettingsEditor(registered);var rows=editor.Rows();
        var fixedLength=rows.Single(r=>r.Path.Contains("logistics")&&r.Path[^1]=="codeLength");Check(fixedLength.ReadOnly&&editor.Value(fixedLength)=="48","Logistics code length can be edited.");
        var mode=rows.Single(r=>r.Path.Contains("plantCode")&&r.Path[^1]=="sourceMode");Check(mode.Choices!.Contains("Константа"),"Source presets are not dropdowns.");editor.Set(mode,"Поле");Check(editor.Build().Application.Logistics.PlantCode.SourceMode=="Field","Source mode did not round trip.");
        var field=rows.Single(r=>r.Path.Contains("plantCode")&&r.Path[^1]=="sourceField");Check(field.AllowCustom&&field.Choices!.Contains("ProductEKN"),"Field sources cannot be mapped.");
    }
    private sealed class ArticleStore(ArticleRecord article):IArticleStore {
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct)=>Task.FromResult<ArticleRecord?>(article.Code==code?article:null);
        public Task StoreArticleAsync(ArticleRecord value,CancellationToken ct)=>throw new Exception("Manual source must not be overwritten.");
    }
    private sealed class NoRemote:IErpArticleSource {
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct)=>throw new Exception("Manual source queried ERP.");
    }
}
