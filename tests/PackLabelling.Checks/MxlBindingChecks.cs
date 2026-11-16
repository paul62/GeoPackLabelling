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
            Check(LabelIdentity.Hash(await File.ReadAllBytesAsync(path))==hash,"Service or visual editor overwrote the 1C MXL.");
        } finally{Directory.Delete(root,true);}
    }
}
