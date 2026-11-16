using System.Collections.Immutable;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

internal static class ArticlePreviewChecks {
    private static void Check(bool value,string text){if(!value)throw new Exception(text);}
    public static async Task ReadOnlySources() {
        var article=ArticleChecks.Example();article=article with{LocalFields=article.LocalFields.Add("Бригада","2").Add("__packlabelling_secret","hidden")};
        var local=new Store{Value=article};var remote=new Source{Value=ArticleChecks.Example("00009999")};
        var options=new EquipmentOptions{ConnectionString="configured-test-source",ErpArticles=new(){Enabled=true},Markers=[new(){Id=MarkerId.Roll}]};
        var state=new RuntimeState(options);var before=state.Snapshot();
        var source=new SelectedArticlePreviewSource(local,remote,state,options,Path.GetTempPath());
        var first=await source.ReadAsync(MarkerId.Roll,article.Code,PreviewArticleSource.Local,default);
        Check(first.Product==article.Product()&&first.Fields["Номенклатура"]==article.Product().Name&&first.Fields["НормативныйДокумент"]=="ТУ ТЕСТ"&&first.Fields["Бригада"]=="2","Local fields or standard aliases lost.");
        Check(!first.Fields.ContainsKey("УникКод")&&!first.Fields.ContainsKey("UNIT_NUMBER")&&!first.Fields.ContainsKey("__packlabelling_secret"),"Preview created a new production identifier or exposed internal metadata.");
        var second=await source.ReadAsync(MarkerId.Roll,null,PreviewArticleSource.ErpCurrent,default);
        Check(second.Product.Code=="00009999"&&second.Source==PreviewArticleSource.ErpCurrent&&remote.CurrentReads==1&&remote.CodeReads==0,"ERP preview did not read the unique current row.");
        Check(local.Reads==1&&local.Writes==0&&state.Snapshot().Product==before.Product&&state.Snapshot().Revision==before.Revision,"Choosing preview data mutated the cache or active production.");
        remote.Error=new ErpUnavailableException("offline");bool failed=false;
        try{await source.ReadAsync(MarkerId.Roll,null,PreviewArticleSource.ErpCurrent,default);}catch(ErpUnavailableException){failed=true;}
        Check(failed&&local.Reads==1,"Unavailable ERP silently selected a cached article.");
        remote.Error=new InvalidDataException("ambiguous");failed=false;
        try{await source.ReadAsync(MarkerId.Roll,null,PreviewArticleSource.ErpCurrent,default);}catch(InvalidDataException){failed=true;}
        Check(failed&&local.Writes==0,"An ambiguous ERP selection was accepted or cached.");
        var commands=new OperatorCommands(state,new SimulationRepository(),[],articlePreview:source);
        var reply=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:MarkerId.Roll,ProductCode:article.Code,PreviewSource:PreviewArticleSource.Local),default);
        var wire=JsonSerializer.Deserialize<UiReply>(JsonSerializer.Serialize(reply,WireJson.Options),WireJson.Options)!;
        Check(wire.Accepted&&wire.ArticlePreview?.Fields["Бригада"]=="2"&&wire.Snapshot.Product==before.Product,"Preview data did not survive the operator IPC contract.");
        var profile=LabelChecks.Profile(203,"WindowsDriver");profile.JobBindings.Clear();profile.JobBindings["Номенклатура"]="ProductCategory";
        options.Markers[0].MxlProfileFile="preview-fixture.json";options.MxlProfiles["preview-fixture.json"]=JsonSerializer.Serialize(profile);
        var configured=await source.ReadAsync(MarkerId.Roll,article.Code,PreviewArticleSource.Local,default);
        Check(!configured.Fields.ContainsKey("Номенклатура"),"A convenience alias overrode the explicit profile binding.");
        Check(ArticleMxlPreview.Render(LabelChecks.Source(),configured).Image.Png.Length>100,"An explicit profile binding conflicted with a fallback alias.");
        options.Markers[0].TemplateFile="roll.mxl";
        options.Markers.Add(new(){Id=MarkerId.PalletSide1,TemplateFile="pallet.mxl",MxlProfileFile="pallet.json"});
        var palletProfile=LabelChecks.Profile(300,"WindowsDriver");options.MxlProfiles["pallet.json"]=JsonSerializer.Serialize(palletProfile);
        var automatic=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,ProductCode:article.Code,PreviewTemplate:"PALLET.MXL"),default);
        Check(automatic.Accepted&&automatic.ArticlePreview?.Marker==MarkerId.PalletSide1&&
            JsonSerializer.Deserialize<LabelProfile>(automatic.ArticlePreview.ProfileJson!)!.Dpi==300,
            "Opening a pallet template defaulted to roll data after removing the marker selector.");
        var unknown=await source.ReadAsync(MarkerId.Roll,article.Code,PreviewArticleSource.Local,default,"external.mxl");
        Check(unknown.Warnings.Any(w=>w.Contains("не найден в назначениях",StringComparison.Ordinal)),"Unregistered MXL silently claimed a known printer context.");
        options.Markers[0].TemplateFile="pallet.mxl";
        var ambiguous=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,ProductCode:article.Code,PreviewTemplate:"pallet.mxl"),default);
        Check(!ambiguous.Accepted,"An ambiguous roll/pallet template guessed its data context.");
        local.Value=article with{Fields=article.Fields.SetItem("LabelTemplate","mapped")};
        options.ErpArticles.Templates["mapped"]=new(){RollMxl="other-roll.mxl",RollProfile="preview-fixture.json",PalletMxl="pallet.mxl",PalletProfile="pallet.json"};
        var assigned=await source.ReadAsync(MarkerId.Roll,article.Code,PreviewArticleSource.Local,default,"pallet.mxl");
        Check(assigned.Marker==MarkerId.PalletSide1&&JsonSerializer.Deserialize<LabelProfile>(assigned.ProfileJson!)!.Dpi==300,
            "The selected article's ERP assignment did not take precedence over marker fallbacks.");
    }
    public static Task FilledRaster() {
        var bytes=LabelChecks.Source();var profile=LabelChecks.Profile(203,"WindowsDriver");profile.JobBindings.Clear();
        var values=LabelChecks.Values();var product=new ProductData("00001234","ТЕСТ","42",new(2026,10,16));
        var data=new ArticlePreviewData(product,MarkerId.Roll,values,JsonSerializer.Serialize(profile),[]);
        var result=ArticleMxlPreview.Render(bytes,data);
        var expected=new MxlConverter().Convert(MxlDocument.Load(bytes),profile,values,previewOnly:true);
        Check(result.MissingFields.Length==0&&result.Image.Png.SequenceEqual(expected.Png),"The filled preview differs from rendering the displayed fields directly.");
        var missing=new Dictionary<string,string>(values);missing.Remove("Номенклатура");missing.Remove("УникКод");
        result=ArticleMxlPreview.Render(bytes,data with{Fields=missing});
        Check(result.MissingFields.Contains("Номенклатура")&&result.MissingFields.Contains("УникКод")&&result.Image.Png.Length>100,"Missing article fields rejected the complete layout or were hidden.");
        Check(!missing.ContainsKey("УникКод")&&result.Image.Warnings.Any(w=>w.Contains("[?]",StringComparison.Ordinal)),"Preview generated a replacement QR or did not identify missing fields.");
        return Task.CompletedTask;
    }
    private sealed class Store:IArticleStore {
        public ArticleRecord Value=ArticleChecks.Example();public int Reads,Writes;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){Reads++;return Task.FromResult<ArticleRecord?>(Value.Code==code?Value:null);}
        public Task StoreArticleAsync(ArticleRecord article,CancellationToken ct){Writes++;Value=article;return Task.CompletedTask;}
    }
    private sealed class Source:IErpArticleSource,ICurrentErpArticleSource {
        public ArticleRecord Value=ArticleChecks.Example();public int CurrentReads,CodeReads;public Exception? Error;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){CodeReads++;throw new Exception("The preview must not select production through an exact ERP lookup.");}
        public Task<ArticleRecord?> ReadCurrentArticleAsync(CancellationToken ct){CurrentReads++;if(Error is not null)throw Error;return Task.FromResult<ArticleRecord?>(Value);}
    }
}
