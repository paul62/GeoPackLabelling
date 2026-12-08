using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

internal static class MxlBindingChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static LabelProfile Profile(string json)=>JsonSerializer.Deserialize<LabelProfile>(json)!;
    public static Task GeometryAndCompatibility() {
        byte[] bytes=LabelChecks.Source();string hash=LabelIdentity.Hash(bytes);
        var original=LabelChecks.Profile();string json=JsonSerializer.Serialize(original);
        var model=new MxlBindingEditor(bytes,json);var document=MxlDocument.Load(bytes);
        Check(model.Targets.Any(t=>t.Kind==MxlBindingKind.Parameter&&t.Name=="Номенклатура"),"1C template parameter was not selectable.");
        Check(model.Targets.Count(t=>t.Kind==MxlBindingKind.Barcode)==2&&model.Targets.Any(t=>t.Kind==MxlBindingKind.NamedText),"Named drawing/text targets lost.");
        Check(model.Targets.All(t=>t.Left>=0&&t.Top>=0&&t.Right<=1&&t.Bottom<=1&&t.Right>t.Left&&t.Bottom>t.Top),"Hit targets do not fit the source image.");
        var name=model.Targets.First(t=>t.Kind==MxlBindingKind.Parameter&&t.Name=="Номенклатура");
        model.Bind(name,"ProductCategory");Check(model.Source(name)=="ProductCategory","Parameter source did not change.");
        var barcode=model.Targets.Single(t=>t.Kind==MxlBindingKind.Barcode&&t.Name=="EAN13_Доп_0_ОБР_У0");
        var caption=model.Targets.Single(t=>t.Kind==MxlBindingKind.NamedText&&t.Name=="EAN13_Доп_0_ОБР_У0_text");
        model.Bind(barcode,"EANCodeSingle","Ean13");model.Bind(caption,"EANCodeSingle");model.ValidateForPrinting();
        var edited=Profile(model.ProfileJson);
        Check(edited.JobBindings[edited.Barcodes[barcode.Name].Field]=="EANCodeSingle"&&edited.JobBindings[edited.NamedTextFields[caption.Name]]=="EANCodeSingle","Named targets did not round-trip through existing profile maps.");
        Check(edited.Dpi==original.Dpi&&edited.Language==original.Language&&edited.WidthMm==original.WidthMm&&edited.Rotation==original.Rotation,"Editing bindings changed printer geometry.");
        Check(JsonSerializer.Serialize(original)==json&&LabelIdentity.Hash(bytes)==hash,"Editing mutated the original profile or 1C bytes.");
        Check(document.NamedItems.SequenceEqual(MxlDocument.Load(bytes).NamedItems),"1C names were rewritten.");
        string before=model.ProfileJson;
        foreach(Action invalid in new Action[]{()=>model.Bind(name,""),()=>model.Bind(barcode,"EANCodeSingle","bad"),()=>model.Bind(name with{Id="forged"},"PRODUCT_NAME")}) {
            bool rejected=false;try{invalid();}catch(InvalidDataException){rejected=true;}
            Check(rejected&&model.ProfileJson==before,"Invalid edit partially modified the profile.");
        }
        model.Remove(caption);model.Remove(barcode);model.Remove(name);
        edited=Profile(model.ProfileJson);
        Check(!edited.JobBindings.ContainsKey(name.Name)&&!edited.Barcodes.ContainsKey(barcode.Name)&&!edited.NamedTextFields.ContainsKey(caption.Name),"Removing an override did not restore the 1C source.");
        Check(!edited.JobBindings.Keys.Any(k=>k.StartsWith("__mxl_binding_",StringComparison.Ordinal)),"Removed bindings leaked generated fields.");
        bool incomplete=false;try{model.ValidateForPrinting();}catch(InvalidDataException){incomplete=true;}
        Check(incomplete,"A missing code binding was allowed into production.");
        model.Bind(barcode,"EANCodeSingle","Ean13");model.ValidateForPrinting();
        bytes.AsSpan().Clear();
        Check(LabelIdentity.Hash(model.Render().Png)==LabelIdentity.Hash(MxlFilePreview.Render(LabelChecks.Source()).Png),"Editor retained the caller's mutable MXL bytes.");
        return Task.CompletedTask;
    }
    public static async Task ProductionAndPreview() {
        string root=Path.Combine(Path.GetTempPath(),"MxlBindings-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(root,"Templates"));
        try {
            byte[] bytes=LabelChecks.Source();string hash=LabelIdentity.Hash(bytes);
            string path=Path.Combine(root,"Templates","roll.mxl");await File.WriteAllBytesAsync(path,bytes);
            var profile=LabelChecks.Profile(203,"WindowsDriver");
            var model=new MxlBindingEditor(bytes,JsonSerializer.Serialize(profile));
            var target=model.Targets.First(t=>t.Kind==MxlBindingKind.Parameter&&t.Name=="Номенклатура");
            // Use a new ERP field without relying on a legacy alias's existing value.
            model.Bind(target,"ProductCategory");
            var barcode=model.Targets.Single(t=>t.Kind==MxlBindingKind.Barcode&&t.Name=="EAN13_Доп_0_ОБР_У0");
            var caption=model.Targets.Single(t=>t.Kind==MxlBindingKind.NamedText&&t.Name=="EAN13_Доп_0_ОБР_У0_text");
            model.Bind(barcode,"EANCodeSingle","Ean13");model.Bind(caption,"EANCodeSingle");
            var fields=LabelChecks.Values();fields.Remove("Номенклатура");
            fields["ProductCategory"]="TEST PRODUCT";fields["EANCodeSingle"]=fields["EAN13"];
            var product=new ProductData("100241","TEST PRODUCT",fields["НомерПартии"],new(2026,10,16));
            fields["PRODUCT_NAME"]=product.Name;fields["BATCH"]=product.Batch;fields["BATCH_DATE_SHORT"]="16.10.26";
            var data=new ArticlePreviewData(product,MarkerId.Roll,fields,null,[]);
            // Opening the preview editor with existing ERP aliases must allow a deliberate
            // replacement without changing the article, frozen fields or printer geometry.
            var boundFields=new Dictionary<string,string>(fields){["Номенклатура"]="OLD NAME"};
            var boundData=data with{Fields=boundFields,ProfileJson=JsonSerializer.Serialize(profile)};
            var previewEditor=new MxlBindingEditor(bytes,boundData.ProfileJson,shared:true);
            previewEditor.Bind(previewEditor.Targets.First(t=>t.Name=="Номенклатура"),"ProductCategory");
            var applied=previewEditor.ApplyTo(boundData);
            var result=ArticleMxlPreview.Render(bytes,applied);
            Check(!result.Image.Warnings.Any(w=>w.Contains("[?]",StringComparison.Ordinal)),"Preview editor failed to override an existing ERP alias.");
            Check(applied.Product==boundData.Product&&boundData.Fields["Номенклатура"]=="OLD NAME"&&boundData.ProfileJson==JsonSerializer.Serialize(profile),"Preview binding changed its original article or profile.");
            var appliedProfile=Profile(applied.ProfileJson!);
            Check(appliedProfile.WidthMm==profile.WidthMm&&appliedProfile.HeightMm==profile.HeightMm&&appliedProfile.Dpi==profile.Dpi&&appliedProfile.Rotation==profile.Rotation,"Applying preview bindings changed print dimensions.");
            var nextArticle=boundData with{Fields=new(boundFields){["ProductCategory"]="NEXT ARTICLE"}};
            Check(LabelIdentity.Hash(ArticleMxlPreview.Render(bytes,previewEditor.ApplyTo(nextArticle)).Image.Png)!=LabelIdentity.Hash(result.Image.Png),"Changing the selected article retained old substitution values.");
            Check(new MxlBindingEditor(bytes).Targets.Count>0,"Opening bindings without article data requires a profile.");
            var preview=model.Render(data);
            Check(preview.Png.Length>1000&&!preview.Warnings.Any(w=>w.Contains("[?]",StringComparison.Ordinal)),"Visual preview did not resolve the saved sources.");
            fields.Remove("ProductCategory");
            Check(model.Render(data).Warnings.Any(w=>w.Contains("[?]",StringComparison.Ordinal)),"Missing source was hidden in the editor preview.");
            fields["ProductCategory"]="TEST PRODUCT";
            var options=new EquipmentOptions{Markers=[new(){Id=MarkerId.Roll,TemplateFile="roll.mxl",MxlProfileFile="roll.json",Transport="WindowsDriver",WindowsDpi=203}],MxlProfiles=new(){["roll.json"]=model.ProfileJson}};
            // Follow the same import/build path as the administrator form, then render in the service.
            var settings=new ApplicationSettingsEditor(RegisteredApplicationSettings.From(options));settings.ImportProfile("roll.json",model.ProfileJson);
            var saved=settings.Build().Application;
            var unit=new UnitData(UnitKind.Roll,"000001",product,10,0){LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(fields))};
            var job=new PrintJob(Guid.NewGuid(),"visual-bindings",MarkerId.Roll,unit,1,JobStage.Queued);
            var printed=await new MxlPrintRenderer(saved,root).PrepareAsync(job,default);
            Check(printed.Png is {Length:>1000}&&printed.Dpi==203&&printed.Language=="WindowsDriver","Edited profile was not accepted by the production renderer.");
            Check(printed.WindowsMedia is null,"An existing template lost the queue default.");
            var paper=new WindowsMediaFormat("USER 4 × 3",1016,762);
            settings.ImportWindowsMedia(new Dictionary<string,WindowsMediaFormat>{{"ROLL.MXL",paper}});
            saved=settings.Build().Application;
            MxlDataProfiles.Validate(saved);
            var withPaper=await new MxlPrintRenderer(saved,root).PrepareAsync(job,default);
            Check(withPaper.WindowsMedia==paper&&withPaper.Png!.SequenceEqual(printed.Png!),
                "Selecting a Windows form changed the raster or failed to reach production.");
            var frozen=PrintArtifact.Create(job,withPaper);
            Check(JsonSerializer.Deserialize<LabelPreviewInfo>(JsonSerializer.Serialize(frozen.Info,WireJson.Options),WireJson.Options)?.WindowsMedia==paper,
                "The archived print metadata lost the selected medium.");
            var store=new MemoryPrintArtifactStore();
            await store.SaveArtifactAsync(frozen,default);
            var repeat=job with {Id=Guid.NewGuid(),RetryRoot=job.Id};
            var archived=new ArchivedPrintRenderer(new MxlPrintRenderer(options,root),store,new RuntimeState(options));
            await archived.RenderAsync(repeat,default);
            Check((await store.ReadArtifactAsync(repeat.Id,default))?.Info.WindowsMedia==paper,
                "Reprinting selected the current queue default instead of the archived form.");
            var captionProfile=Profile(model.ProfileJson);
            captionProfile.NamedTextFields[caption.Name]="QR_CAPTION";captionProfile.JobBindings["QR_CAPTION"]=QrRules.VariablePartField;
            saved.MxlProfiles["roll.json"]=JsonSerializer.Serialize(captionProfile);
            var captionFields=new Dictionary<string,string>(fields){["QRSiteAddress"]="test.",["QRManufacturer"]="01",
                ["УникКод"]=MxlCodePreview.Generate("Qr","test.01")};
            var captionUnit=unit with{LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(captionFields))};
            var captionPrint=await new MxlPrintRenderer(saved,root).PrepareAsync(job with{Unit=captionUnit},default);
            var captionPreview=ArticleMxlPreview.Render(bytes,data with{Fields=captionFields,ProfileJson=saved.MxlProfiles["roll.json"]});
            Check(captionPrint.Png!.SequenceEqual(captionPreview.Image.Png)&&!captionUnit.LabelFields!.ContainsKey(QrRules.VariablePartField),"Production and preview disagree on the QR suffix, or rendering mutated a frozen unit.");
            model.ConfigureComputedFields(new Dictionary<string,string>{{"Description","{ProductCategory}, линия 12"},{"UnusedOtherLayout","{ABSENT_ERP_FIELD}"}});
            model.Bind(target,"Description");saved.MxlProfiles["roll.json"]=model.ProfileJson;
            var customPrint=await new MxlPrintRenderer(saved,root).PrepareAsync(job,default);
            var customPreview=ArticleMxlPreview.Render(bytes,data with{ProfileJson=model.ProfileJson});
            Check(customPrint.Png!.SequenceEqual(customPreview.Image.Png)&&!customPreview.Image.Warnings.Any(w=>w.Contains("ABSENT_ERP_FIELD",StringComparison.Ordinal)),"Computed fields differed between preview and production or an unrelated layout field blocked rendering.");
            Check(LabelIdentity.Hash(await File.ReadAllBytesAsync(path))==hash,"Service or visual editor overwrote the 1C MXL.");
        } finally{Directory.Delete(root,true);}
    }
}
