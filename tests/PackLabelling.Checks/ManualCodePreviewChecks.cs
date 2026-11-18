using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Labels;
using ZXing;

internal static class ManualCodePreviewChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static void Reject(Action action) {
        try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid manual preview code was accepted.");
    }
    public static Task SamplesAndValidation() {
        var seen=new HashSet<string>();
        foreach(string type in new[]{"Qr","Ean13","Code128"})for(int i=0;i<50;i++) {
            string value=MxlCodePreview.Generate(type);MxlCodePreview.Validate(new("test",type,value));
            Check(seen.Add(type+":"+value),"Sample generation repeated a payload.");
            if(type=="Qr")Check(value.Length==QrRules.Length,"QR sample length changed.");
            if(type=="Ean13")Check(MxlConverter.ValidEan13(value),"Sample EAN checksum is invalid.");
            if(type=="Code128")LogisticsRules.Validate(value);
        }
        Reject(()=>MxlCodePreview.Generate(""));
        string prefix="https://x/01";
        string sample=MxlCodePreview.Generate("Qr",prefix);
        Check(sample.Length==QrRules.Length&&sample.StartsWith(prefix,StringComparison.Ordinal),"QR sample discarded its article prefix.");
        var parts=new Dictionary<string,string>{{"УникКод",sample},{"QRSiteAddress","https://x/"},{"QRManufacturer","01"},{QrRules.VariablePartField,"STALE"}};
        QrRules.BindVariablePart(parts);
        Check(parts[QrRules.VariablePartField]==sample[prefix.Length..],"Variable QR text differs from the generated payload.");
        parts["УникКод"]=new('x',QrRules.Length);QrRules.BindVariablePart(parts);
        Check(!parts.ContainsKey(QrRules.VariablePartField),"A mismatched QR retained stale protection text.");
        parts.Remove("QRManufacturer");QrRules.BindVariablePart(parts,sample);
        Check(!parts.ContainsKey(QrRules.VariablePartField),"Variable QR text was guessed without its prefix.");
        foreach(var code in new[]{new PreviewCode("x","Qr",new string('x',26)),new("x","Qr",new string(' ',27)),new("x","Code128","   "),new("x","Ean13","1234567890123"),new("x","Code128","тест"),new("x","Code128","abc\n"),new("x","","123")})Reject(()=>MxlCodePreview.Validate(code));
        return Task.CompletedTask;
    }
    public static Task RenderAndDecode() {
        var bytes=LabelChecks.Source();var profile=LabelChecks.Profile(203,"WindowsDriver");profile.JobBindings.Clear();
        var fields=LabelChecks.Values();string fieldsBefore=JsonSerializer.Serialize(fields),profileJson=JsonSerializer.Serialize(profile);
        var data=new ArticlePreviewData(new("00001234","ТЕСТ","42",new(2026,10,16)),MarkerId.Roll,fields,profileJson,[]);
        var described=MxlCodePreview.Describe(bytes,data);Check(described.Length==2&&described.All(c=>c.Value.Length>0),"Configured code values not shown in the editor.");
        var codes=new[]{new PreviewCode("QRкод1","Qr",MxlCodePreview.Generate("Qr")),new("EAN13_Доп_0_ОБР_У0","Ean13",MxlCodePreview.Generate("Ean13"))};
        var rendered=MxlCodePreview.Render(bytes,data,codes);
        Check(LabelChecks.Decode(rendered.Image.Raster,BarcodeFormat.QR_CODE)==codes[0].Value,"Manual QR differs from decoded raster.");
        Check(LabelChecks.Decode(rendered.Image.Raster,BarcodeFormat.EAN_13)==codes[1].Value,"Manual EAN differs from decoded raster.");
        Check(JsonSerializer.Serialize(fields)==fieldsBefore&&data.ProfileJson==profileJson,"Manual codes changed article fields or production profile.");
        // A source file can be filled and printed without the service, ERP, or an article.
        var source=MxlCodePreview.Render(bytes,null,codes);
        Check(LabelChecks.Decode(source.Image.Raster,BarcodeFormat.QR_CODE)==codes[0].Value,"Source-only manual QR did not render.");
        Check(LabelChecks.Decode(source.Image.Raster,BarcodeFormat.EAN_13)==codes[1].Value,"Source-only manual EAN did not render.");
        var sourceTargets=MxlCodePreview.Describe(bytes,null);
        Check(sourceTargets.Select(c=>c.Symbology).Order().SequenceEqual(new[]{"Ean13","Qr"}),
            "Source-only generator did not recognize the named code areas or found an absent Code 128.");
        var packaging=PackagingMxl.Create();
        var packagingTargets=MxlCodePreview.Describe(packaging,null);
        Check(packagingTargets.Any(c=>c.Symbology=="Code128")&&packagingTargets.All(c=>c.Symbology!="Qr"),
            "Deleted QR drawings made a generator option available for the packaging template.");
        var logistics=packagingTargets.Single(c=>c.Symbology=="Code128") with{Value=MxlCodePreview.Generate("Code128")};
        var packed=MxlCodePreview.Render(packaging,null,[logistics]);
        Check(LabelChecks.Decode(packed.Image.Raster,BarcodeFormat.CODE_128)==logistics.Value,
            "Generated logistics code did not fit its own named area.");
        Reject(()=>MxlCodePreview.Render(bytes,data,[codes[1] with{Symbology="Code128",Value="123456789012"}]));
        Reject(()=>MxlCodePreview.Render(bytes,null,[codes[1] with{Symbology="Qr",Value=codes[0].Value}]));
        var mismatched=LabelChecks.Profile(203,"WindowsDriver");
        mismatched.Barcodes[codes[1].Name].Symbology="Qr";
        Check(MxlCodePreview.Describe(bytes,data with{ProfileJson=JsonSerializer.Serialize(mismatched)}).All(code=>code.Name!=codes[1].Name),
            "An old mismatched profile enabled QR generation in the named EAN area.");
        Reject(()=>MxlCodePreview.Render(bytes,data,[codes[0] with{Value="bad"}]));
        Reject(()=>MxlCodePreview.Render(bytes,data,[codes[1] with{Value="1234567890123"}]));
        Reject(()=>MxlCodePreview.Render(bytes,data,[codes[0] with{Name="missing"}]));
        Reject(()=>MxlCodePreview.Render(bytes,data,[codes[0],codes[0]]));
        // Manual overrides must also reach caption aliases without modifying the article.
        profile.JobBindings["EAN13"]="EAN_SOURCE";profile.JobBindings["EAN_CAPTION"]="EAN_SOURCE";
        profile.NamedTextFields["EAN13_Доп_0_ОБР_У0_text"]="EAN_CAPTION";
        var aliased=new Dictionary<string,string>(fields){["EAN_SOURCE"]=fields["EAN13"],["EAN_CAPTION"]=fields["EAN13"]};
        var aliasData=data with{Fields=aliased,ProfileJson=JsonSerializer.Serialize(profile)};
        var aliasResult=MxlCodePreview.Render(bytes,aliasData,codes);
        var expectedFields=new Dictionary<string,string>(aliased){["УникКод"]=codes[0].Value,["EAN13"]=codes[1].Value,["EAN_SOURCE"]=codes[1].Value,["EAN_CAPTION"]=codes[1].Value};
        var expected=new MxlConverter().Convert(MxlDocument.Load(bytes),profile,expectedFields,previewOnly:true);
        Check(aliasResult.Image.Png.SequenceEqual(expected.Png)&&aliased["EAN_SOURCE"]==fields["EAN13"],"Manual code and caption aliases diverged or mutated the source.");
        profile.JobBindings["EAN13"]="ABSENT_ERP_FIELD";
        var incomplete=data with{ProfileJson=JsonSerializer.Serialize(profile)};
        Check(MxlCodePreview.Render(bytes,incomplete,[codes[0]]).MissingFields.Contains("EAN13"),"An unrelated manual QR enabled a stale EAN fallback.");
        Check(!MxlCodePreview.Render(bytes,incomplete,codes).MissingFields.Contains("EAN13"),"An explicit EAN override did not fill a missing profile binding.");
        var restored=MxlCodePreview.Render(bytes,data,[]).Image;
        Check(restored.Png.SequenceEqual(ArticleMxlPreview.Render(bytes,data).Image.Png),"Clearing manual codes did not restore the article raster.");
        var variableProfile=LabelChecks.Profile(203,"WindowsDriver");variableProfile.JobBindings.Clear();
        variableProfile.JobBindings["QR_CAPTION"]=QrRules.VariablePartField;
        variableProfile.NamedTextFields["EAN13_Доп_0_ОБР_У0_text"]="QR_CAPTION";
        var variableFields=new Dictionary<string,string>(fields){["QRSiteAddress"]="https://x/",["QRManufacturer"]="01"};
        string qrSample=MxlCodePreview.Generate("Qr","https://x/01");
        var variableData=data with{Fields=variableFields,ProfileJson=JsonSerializer.Serialize(variableProfile)};
        var variableCodes=new[]{codes[0] with{Value=qrSample},codes[1]};
        var variableResult=MxlCodePreview.Render(bytes,variableData,variableCodes);
        // Prefix length is computed from the actual article, independently of QRUniqueLength.
        string suffix=qrSample[(variableFields["QRSiteAddress"]+variableFields["QRManufacturer"]).Length..];
        var expectedVariable=new Dictionary<string,string>(variableFields){["УникКод"]=qrSample,["EAN13"]=codes[1].Value,
            [QrRules.VariablePartField]=suffix,["QR_CAPTION"]=suffix};
        var expectedResult=new MxlConverter().Convert(MxlDocument.Load(bytes),variableProfile,expectedVariable,previewOnly:true);
        Check(variableResult.Image.Png.SequenceEqual(expectedResult.Png)&&variableFields["УникКод"]==fields["УникКод"],"Manual QR and its variable caption diverged or changed the article.");
        return Task.CompletedTask;
    }
}
