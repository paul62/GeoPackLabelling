using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

internal static class SharedDataProfileChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static Task CatalogAndMigration() {
        var first=LabelChecks.Profile();var second=LabelChecks.Profile();second.Rotation=90;
        var options=new EquipmentOptions{Markers=[new(){TemplateFile="a.mxl",MxlProfileFile="a.json"},new(){TemplateFile="b.mxl",MxlProfileFile="b.json"}],
            MxlProfiles=new(){["a.json"]=JsonSerializer.Serialize(first),["b.json"]=JsonSerializer.Serialize(second)}};
        var catalog=new MxlDataProfileCatalog(options);
        Check(catalog.Names.Length==1&&catalog.Assigned("A.MXL")==catalog.Assigned("b.mxl"),"Equivalent substitutions were duplicated by printer geometry.");
        string original=catalog.Names.Single();catalog.Create("Копия",original);catalog.Assign("c.mxl","Копия");catalog.Rename("Копия","Общий");
        Check(catalog.Assigned("c.mxl")=="Общий","Rename lost template references.");
        bool rejected=false;try{catalog.Delete("Общий");}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&catalog.Names.Contains("Общий"),"An in-use data profile was removed.");
        catalog.Assign("c.mxl",original);catalog.Delete("Общий");
        var settings=new ApplicationSettingsEditor(RegisteredApplicationSettings.From(options));settings.ImportDataProfiles(catalog.Build());
        var saved=settings.Build().Application;MxlDataProfiles.Validate(saved);
        Check(saved.MxlDataProfiles.Count==1&&saved.MxlTemplateProfiles.Count==3,"Shared profile or assignments did not survive settings.");
        Check(options.MxlDataProfiles.Count==0&&options.MxlTemplateProfiles.Count==0,"A cancelled draft changed live settings.");
        second.QrQuietZoneModules=0;options.MxlProfiles["b.json"]=JsonSerializer.Serialize(second);
        var differentMargins=new MxlDataProfileCatalog(options);
        Check(differentMargins.Names.Length==2&&differentMargins.Assigned("a.mxl")!=differentMargins.Assigned("b.mxl"),"Migration merged profiles with different QR margins.");
        return Task.CompletedTask;
    }
    public static async Task SharedProfileInProduction() {
        string root=Path.Combine(Path.GetTempPath(),"SharedMxl-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(root,"Templates"));
        try {
            byte[] bytes=LabelChecks.Source();string hash=LabelIdentity.Hash(bytes);
            await File.WriteAllBytesAsync(Path.Combine(root,"Templates","a.mxl"),bytes);await File.WriteAllBytesAsync(Path.Combine(root,"Templates","b.mxl"),bytes);
            var printing=LabelChecks.Profile(203,"WindowsDriver");
            var data=MxlDataProfile.Read(JsonSerializer.Serialize(printing));
            data.QrQuietZoneModules=0;
            data.JobBindings["Номенклатура"]="ProductCategory";
            data.JobBindings["НеВЭтомМакете"]="MissingERPColumn";
            data.Barcodes["QRДругогоМакета"]=new(){Symbology="Qr",Field="OtherQR"};
            var options=new EquipmentOptions{Markers=[new(){Id=MarkerId.Roll,TemplateFile="",Transport="WindowsDriver",WindowsDpi=203}],
                MxlProfiles=new(){["print.json"]=JsonSerializer.Serialize(printing)},
                MxlDataProfiles=new(){["Общий"]=data.Json()},MxlTemplateProfiles=new(){["a.mxl"]="Общий",["b.mxl"]="Общий"},
                ErpArticles=new(){Enabled=false,Templates=new(){["A"]=new(){RollMxl="a.mxl",RollProfile="print.json"},["B"]=new(){RollMxl="b.mxl",RollProfile="print.json"}}}};
            var fields=LabelChecks.Values();fields["ProductCategory"]="PROFILE VALUE";var product=new ProductData("100241",fields["Номенклатура"],fields["НомерПартии"],new(2026,10,16));
            foreach(string name in new[]{"A","B"}) {
                fields["LabelTemplate"]=name;
                var unit=new UnitData(UnitKind.Roll,"000001",product,10,0){LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(fields))};
                var job=new PrintJob(Guid.NewGuid(),name,MarkerId.Roll,unit,1,JobStage.Queued);
                var rendered=await new MxlPrintRenderer(options,root).PrepareAsync(job,default);
                Check(rendered.Png is {Length:>1000}&&rendered.Dpi==203,"Offline article did not select its layout and shared substitutions.");
            }
            options.MxlTemplateProfiles.Remove("b.mxl");
            bool blocked=false;
            try {
                var unit=new UnitData(UnitKind.Roll,"000001",product,10,0){LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(fields))};
                await new MxlPrintRenderer(options,root).PrepareAsync(new(Guid.NewGuid(),"missing",MarkerId.Roll,unit,1,JobStage.Queued),default);
            } catch(InvalidDataException ex){blocked=ex.Message.Contains("не назначен",StringComparison.Ordinal);}
            Check(blocked,"An unassigned layout silently used another profile.");
            Check(LabelIdentity.Hash(await File.ReadAllBytesAsync(Path.Combine(root,"Templates","a.mxl")))==hash,"Editing the catalog changed the 1C file.");
        } finally{Directory.Delete(root,true);}
    }
    public static async Task SeparateRollAndPalletBindings() {
        string root=Path.Combine(Path.GetTempPath(),"MxlKinds-"+Guid.NewGuid().ToString("N"));
        string templates=Path.Combine(root,"Templates");
        try {
            Directory.CreateDirectory(Path.Combine(templates,"Roll"));
            Directory.CreateDirectory(Path.Combine(templates,"Pallet"));
            foreach(var path in new[]{"Roll/A.mxl","Roll/B.mxl","Pallet/УЛ_A.mxl"})
                await File.WriteAllBytesAsync(Path.Combine(templates,path),LabelChecks.Source());
            var data=MxlDataProfile.Read(JsonSerializer.Serialize(LabelChecks.Profile(203,"WindowsDriver")));
            data.JobBindings["Номенклатура"]="RollName";
            MxlProfileFiles.SaveForKind(templates,MarkerId.Roll,"Рулон",data);
            data.JobBindings["Номенклатура"]="PalletName";
            MxlProfileFiles.SaveForKind(templates,MarkerId.PalletSide2,"Поддон",data);
            MxlProfileFiles.SaveForKind(templates,MarkerId.Roll,"Рулон 100×75",MxlProfileFiles.ReadForKind(templates,MarkerId.Roll)!.Data);
            Check(MxlProfileFiles.ReadForKind(templates,MarkerId.PalletSide1)?.Data?.JobBindings["Номенклатура"]=="PalletName",
                "The two pallet sides did not share their bindings or a roll rename changed them.");
            var options=new EquipmentOptions{Markers=[
                new(){Id=MarkerId.Roll,Transport="WindowsDriver",WindowsDpi=203},
                new(){Id=MarkerId.PalletSide1,Transport="WindowsDriver",WindowsDpi=203}
            ]};
            var choices=new ArticleTemplateCatalog(options,root).List(default);
            Check(choices.Roll.SequenceEqual(new[]{"Roll/A.mxl","Roll/B.mxl"})&&choices.Pallet.SequenceEqual(new[]{"Pallet/УЛ_A.mxl"}),
                "The article selector mixed roll and pallet templates.");
            var fields=LabelChecks.Values();
            fields["RollName"]="ROLL PRINT";
            fields["PalletName"]="PALLET PRINT";
            fields["PalletLabelTemplate"]="Legacy";
            var product=new ProductData("100241",fields["Номенклатура"],fields["НомерПартии"],new(2026,10,16));
            var renderer=new MxlPrintRenderer(options,root);
            async Task<byte[]> Print(MarkerId marker,string template) {
                var kind=marker==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet;
                fields["LabelTemplate"]=template;
                var unit=new UnitData(kind,"000001",product,10,0){LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(fields))};
                var job=new PrintJob(Guid.NewGuid(),template,marker,unit,1,JobStage.Queued);
                return (await renderer.PrepareAsync(job,default)).Png!;
            }
            var rollA=await Print(MarkerId.Roll,"A");
            var rollB=await Print(MarkerId.Roll,"B.mxl");
            var pallet=await Print(MarkerId.PalletSide1,"A");
            Check(rollA.AsSpan().SequenceEqual(rollB),"Different roll templates did not use the same roll bindings.");
            Check(!rollA.AsSpan().SequenceEqual(pallet),"The pallet must use its own ERP template and bindings.");
        } finally {Directory.Delete(root,true);}
    }
    public static async Task BindingsBesideTemplate() {
        string root=Directory.CreateTempSubdirectory("PackLabelling-TemplateBindings-").FullName;
        try {
            string roll=Directory.CreateDirectory(Path.Combine(root,"RollCatalog")).FullName;
            string pallet=Directory.CreateDirectory(Path.Combine(root,"PalletCatalog")).FullName;
            byte[] mxl=LabelChecks.Source();
            string rollFile=Path.Combine(roll,"Brand.mxl");
            await File.WriteAllBytesAsync(rollFile,mxl);
            await File.WriteAllBytesAsync(Path.Combine(pallet,"УЛ_Brand.mxl"),mxl);
            var options=new EquipmentOptions {
                RollTemplatesDirectory=roll,PalletTemplatesDirectory=pallet,
                Markers=[new(){Id=MarkerId.Roll,Transport="WindowsDriver",WindowsDpi=203},
                    new(){Id=MarkerId.PalletSide1,Transport="WindowsDriver",WindowsDpi=203}]
            };
            var data=MxlDataProfile.Read(JsonSerializer.Serialize(LabelChecks.Profile(203,"WindowsDriver")));
            data.JobBindings["Номенклатура"]="ProductTypeEN";
            var media=new WindowsMediaFormat("USER 4 × 3",1016,762);
            MxlProfileFiles.SaveForTemplate(options,root,"Roll/Brand.mxl",new(data,800,media));
            data.JobBindings["Номенклатура"]="ProductCategory";
            MxlProfileFiles.SaveForTemplate(options,root,"Pallet/УЛ_Brand.mxl",new(data,1200,null));
            var choices=new ArticleTemplateCatalog(options,root).List(default);
            Check(choices.Roll.SequenceEqual(["Roll/Brand.mxl"])&&choices.Pallet.SequenceEqual(["Pallet/УЛ_Brand.mxl"]),
                "The local selector did not use the separately configured directories.");
            var fields=LabelChecks.Values();
            fields["LabelTemplate"]="Brand";
            fields["ProductCategory"]="PALLET";
            var product=new ProductData("100241",fields["Номенклатура"],fields["НомерПартии"],new(2026,10,16));
            var renderer=new MxlPrintRenderer(options,root);
            Task<PreparedPrint> Prepare(MarkerId marker,UnitKind kind) {
                var unit=new UnitData(kind,"000001",product,10,0){LabelFields=LabelFieldsConverter.Parse(JsonSerializer.Serialize(fields))};
                return renderer.PrepareAsync(new(Guid.NewGuid(),"test",marker,unit,1,JobStage.Queued),default);
            }
            var rollPrint=await Prepare(MarkerId.Roll,UnitKind.Roll);
            var palletPrint=await Prepare(MarkerId.PalletSide1,UnitKind.Pallet);
            Check(rollPrint.BlowAfterSensorMs==800&&rollPrint.WindowsMedia==media&&rollPrint.Warnings!.Any(w=>w.Contains("Номенклатура",StringComparison.Ordinal)),
                "An empty optional ERP text field blocked printing or lost the template settings.");
            Check(palletPrint.BlowAfterSensorMs==1200&&palletPrint.WindowsMedia is null&&rollPrint.Png is {} raster&&
                !raster.SequenceEqual(palletPrint.Png!),"The pallet did not resolve its prefixed template and independent bindings.");
            Check((await File.ReadAllBytesAsync(rollFile)).SequenceEqual(mxl)&&File.Exists(Path.Combine(roll,"Brand.bindings.json")),
                "Saving bindings modified the 1C template.");
            fields.Remove("УникКод");
            bool rejected=false;
            try {await Prepare(MarkerId.Roll,UnitKind.Roll);}
            catch(InvalidDataException ex){rejected=ex.Message.Contains("УникКод",StringComparison.Ordinal);}
            Check(rejected,"A missing QR was treated as optional text.");
        } finally {Directory.Delete(root,true);}
    }

    public static Task ErpQrProtection() {
        var document=MxlDocument.Load(LabelChecks.Source());var fields=LabelChecks.Values();var printing=LabelChecks.Profile(203,"WindowsDriver");
        printing.QrErrorCorrectionField="QRErrorCorrection";
        var fallback=new MxlConverter().Convert(document,printing,fields);
        fields["QRErrorCorrection"]="H";
        var actual=new MxlConverter().Convert(document,printing,fields);
        var expected=LabelChecks.Profile(203,"WindowsDriver");expected.QrErrorCorrection="H";
        Check(LabelIdentity.Hash(actual.Png)==LabelIdentity.Hash(new MxlConverter().Convert(document,expected,fields).Png),"ERP QR level differs from the selected encoder level.");
        Check(LabelIdentity.Hash(actual.Png)!=LabelIdentity.Hash(fallback.Png)&&printing.QrErrorCorrection=="M","ERP override changed the profile default or had no effect.");
        fields["QRErrorCorrection"]="invalid";
        bool rejected=false;try{new MxlConverter().Convert(document,printing,fields);}catch(InvalidDataException ex){rejected=ex.Message.Contains("QRErrorCorrection",StringComparison.Ordinal);}
        Check(rejected,"An invalid ERP level was silently accepted.");
        fields["QRErrorCorrection"]="";
        Check(LabelIdentity.Hash(new MxlConverter().Convert(document,printing,fields).Png)==LabelIdentity.Hash(fallback.Png),"Empty ERP field did not retain the configured default.");
        return Task.CompletedTask;
    }
}
