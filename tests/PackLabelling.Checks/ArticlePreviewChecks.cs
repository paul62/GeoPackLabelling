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
        var local=new Store{Value=article};var remote=new Source{Value=ArticleChecks.Example("009999")};
        var options=new EquipmentOptions{ConnectionString="configured-test-source",ErpArticles=new(){Enabled=true},Markers=[new(){Id=MarkerId.Roll}]};
        var state=new RuntimeState(options);var before=state.Snapshot();
        var source=new SelectedArticlePreviewSource(local,remote,state,options,Path.GetTempPath());
        var first=await source.ReadAsync(MarkerId.Roll,article.Code,PreviewArticleSource.Local,default);
        Check(first.Product==article.Product()&&first.Fields["Номенклатура"]==article.Product().Name&&first.Fields["НормативныйДокумент"]=="ТУ ТЕСТ"&&first.Fields["Бригада"]=="2","Local fields or standard aliases lost.");
        Check(!first.Fields.ContainsKey("УникКод")&&!first.Fields.ContainsKey("UNIT_NUMBER")&&!first.Fields.ContainsKey("__packlabelling_secret"),"Preview created a new production identifier or exposed internal metadata.");
        var second=await source.ReadAsync(MarkerId.Roll,null,PreviewArticleSource.ErpCurrent,default);
        Check(second.Product.Code=="009999"&&second.Source==PreviewArticleSource.ErpCurrent&&remote.CurrentReads==1&&remote.CodeReads==0,"ERP preview did not read the unique current row.");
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
        var values=LabelChecks.Values();var product=new ProductData("001234","ТЕСТ","42",new(2026,10,16));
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
    public static async Task ManualPrintUsesFrozenBatch() {
        var catalogArticle=ArticleChecks.Example();
        var confirmed=BatchCoordinator.WithBatch(catalogArticle,"41",new(2026,10,15));
        var local=new Store{Value=catalogArticle};
        var remote=new Source{Value=confirmed};
        string root=Directory.CreateTempSubdirectory("PackLabelling-ManualQr-").FullName;
        try {
            string templates=Directory.CreateDirectory(Path.Combine(root,"Templates")).FullName;
            var bytes=LabelChecks.Source();
            await File.WriteAllBytesAsync(Path.Combine(templates,"roll.mxl"),bytes);
            var marker=new MarkerOptions{Id=MarkerId.Roll,Transport="WindowsDriver",WindowsDpi=203,TemplateFile="roll.mxl",MxlProfileFile="roll.json"};
            var options=new EquipmentOptions{Markers=[marker],ConnectionString="configured-test-source",ErpArticles=new(){Enabled=true}};
            var profile=LabelChecks.Profile(203,"WindowsDriver");profile.JobBindings.Clear();
            options.MxlProfiles[marker.MxlProfileFile]=JsonSerializer.Serialize(profile);
            var artifacts=new MemoryPrintArtifactStore();
            await using var f=new Fixture(state=>new ArchivedPrintRenderer(new MxlPrintRenderer(options,root),artifacts,state));
            await f.Start();f.State.SetDatabase(true);f.State.SetProduct(confirmed.Product());
            var fields=LabelChecks.Values();
            fields.Remove("УникКод");
            foreach(var pair in confirmed.Fields)if(pair.Value is not null)fields[pair.Key]=pair.Value;
            fields["НомерПартии"]="41";
            f.State.SetUnit(f.Roll with{Product=confirmed.Product(),LabelFields=fields.ToImmutableSortedDictionary(StringComparer.Ordinal)});
            var source=new SelectedArticlePreviewSource(local,remote,f.State,options,root);
            var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values,artifacts,articlePreview:source);
            var openPreview=new UiRequest(Guid.NewGuid(),CommandKind.ReadArticlePreview,MarkerId.Roll,ProductEkn:confirmed.Code);
            var before=await commands.ExecuteAsync(openPreview,default);
            Check(before.Accepted&&before.ArticlePreview?.Fields.ContainsKey("УникКод")==false,"Opening the preview before printing generated a QR.");
            var sent=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll),default);
            Check(sent.Accepted,"Manual print failed: "+sent.Message);
            var job=f.Repository.Jobs.Single();
            string qr=job.Unit.LabelFields!["УникКод"];
            Check(sent.Snapshot.Previews?.Single().JobId==job.Id,"Manual print did not publish its archived PNG.");
            // The main form must use the job image even when the displayed article
            // and the frozen job have different descriptions for the same EKN.
            var status=sent.Snapshot with{Product=sent.Snapshot.Product with{Name="Текущий артикул"}};
            var wire=JsonSerializer.Deserialize<UiSnapshot>(JsonSerializer.Serialize(status,WireJson.Options),WireJson.Options)!;
            var mainPreview=wire.CurrentPrintPreview(UnitKind.Roll);
            Check(mainPreview?.JobId==job.Id,"The main form fell back to the catalogue template after manual printing.");
            var png=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Preview,JobId:mainPreview!.JobId),default);
            using var bitmap=SkiaSharp.SKBitmap.Decode(png.Preview?.Png??throw new InvalidDataException(png.Message));
            var qrReader=new ZXing.BarcodeReaderGeneric{Options=new ZXing.Common.DecodingOptions{PossibleFormats=[ZXing.BarcodeFormat.QR_CODE]}};
            var visibleQr=qrReader.Decode(bitmap.Pixels.Select(p=>p.Red).ToArray(),bitmap.Width,bitmap.Height,ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
            Check(visibleQr?.Text==qr,"The archived image used on the main form had no matching QR.");
            var preview=await commands.ExecuteAsync(openPreview with{Id=Guid.NewGuid(),PreviewTemplate="roll.mxl"},default);
            Check(preview.Accepted&&preview.ArticlePreview is {Product.Batch:"41"} data&&data.Fields.GetValueOrDefault("УникКод")==qr,
                "The preview replaced the confirmed batch or dropped the manual print QR.");
            var rendered=new MxlBindingEditor(bytes,preview.ArticlePreview!.ProfileJson,shared:true).Render(preview.ArticlePreview);
            Check(LabelChecks.Decode(rendered.Raster,ZXing.BarcodeFormat.QR_CODE)==qr,"The displayed QR does not match the manual print job.");
            var erp=await commands.ExecuteAsync(openPreview with{Id=Guid.NewGuid(),PreviewSource=PreviewArticleSource.ErpCurrent},default);
            Check(erp.Accepted&&erp.ArticlePreview?.Fields.ContainsKey("УникКод")==false,"ERP preview inherited a production QR.");
            Check(f.Repository.Jobs.Length==1&&f.Printers[MarkerId.Roll].Calls==1,"Opening a preview created or printed another job.");
        } finally {Directory.Delete(root,true);}
    }
    private sealed class Store:IArticleStore {
        public ArticleRecord Value=ArticleChecks.Example();public int Reads,Writes;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){Reads++;return Task.FromResult<ArticleRecord?>(Value.Code==code?Value:null);}
        public Task<ArticleRecord?> ReadArticleByEknAsync(string ekn,CancellationToken ct)=>ReadArticleAsync(ekn,ct);
        public Task StoreArticleAsync(ArticleRecord article,CancellationToken ct){Writes++;Value=article;return Task.CompletedTask;}
    }
    private sealed class Source:IErpArticleSource,ICurrentErpArticleSource {
        public ArticleRecord Value=ArticleChecks.Example();public int CurrentReads,CodeReads;public Exception? Error;
        public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct){CodeReads++;throw new Exception("The preview must not select production through an exact ERP lookup.");}
        public Task<ArticleRecord?> ReadCurrentArticleAsync(CancellationToken ct){CurrentReads++;if(Error is not null)throw Error;return Task.FromResult<ArticleRecord?>(Value);}
    }
}
