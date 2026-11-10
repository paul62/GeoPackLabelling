using PackLabelling.Labels;
using PackLabelling.Core;
using PackLabelling.Contracts;
using ZXing;

internal static class PackagingMxlChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static Task PreviewAndPrint() {
        CheckSource(PackagingMxl.Create());return Task.CompletedTask;
    }
    private static void CheckSource(byte[] source) {
        var doc=MxlDocument.Load(source);
        Check(doc.RowCount==20&&doc.ColumnCount==21&&doc.Drawings.Count==4&&doc.Pictures.Count==4,"Packaging geometry changed.");
        Check(doc.Warnings.Count==11&&doc.NamedItems.Count==4,"Deleted picture references were not reported independently of live regions.");
        Check(doc.NamedItems.Any(n=>n.Name=="CODE128_3_ОБР_У90")&&doc.NamedItems.All(n=>n.Name!="QRкод2"),"Live and stale barcodes were confused.");
        var preview=MxlFilePreview.Render(source);
        Check(preview.Png.Length>1000&&preview.Warnings.Any(w=>w.Contains("ТекстКода",StringComparison.Ordinal)),"Unfilled packaging preview lost fields.");
        var values=new Dictionary<string,string>{["Номенклатура"]="TEST PRODUCT",["МатериалПродукта"]="TEST MATERIAL",["НормативныйДокумент"]="TEST STANDARD",["ТекстКода"]="PALLET-000001",["Количество"]="120",["ПримечаниеУпакЛист"]="TEST NOTE",["ПлощадьРулона"]="10",["ВесБрутто"]="420",["КоличествоНеделимыхЕдиниц"]="12",["Бригада"]="2",["НомерПартии"]="42",["ЛокальныйНомерСерии"]="000001",["Масса1квм"]="4.0",["ДатаВыпускаБезВека"]="09.11.26",["EAN13"]="4601234567893"};
        var generated=LogisticsCode.Bind(LogisticsCodeChecks.Unit(),LogisticsCodeChecks.Options()).LabelFields!;
        values[LogisticsCode.PayloadField]=generated[LogisticsCode.PayloadField];values[LogisticsCode.CaptionField]=generated[LogisticsCode.CaptionField];
        foreach(int dpi in new[]{203,300,406}) {
            var profile=new LabelProfile{WidthMm=100,HeightMm=150,Dpi=dpi,Language="WindowsDriver",MarginMm=1,AllowFontSubstitution=true,
                Barcodes=new(){["EAN13_1_ОБР_У180"]=new(){Symbology="Ean13",Field="EAN13",Rotation=180,UseCellBounds=true},["CODE128_3_ОБР_У90"]=new(){Symbology="Code128",Field=LogisticsCode.PayloadField,Rotation=90}},
                NamedTextFields=new(){["EAN13_1_ОБР_У180_text"]="EAN13",["CODE128_3_ОБР_У90_text"]=LogisticsCode.CaptionField}};
            if(dpi==203) {
                var invalid=new Dictionary<string,string>(values){[LogisticsCode.PayloadField]=new string('1',47)};bool rejected=false;
                try{new MxlConverter().Convert(doc,profile,invalid);}catch(InvalidDataException ex){rejected=ex.Message.Contains("48",StringComparison.Ordinal);}
                Check(rejected,"MXL rendering accepted an invalid canonical logistics code.");
            }
            var print=new MxlConverter().Convert(doc,profile,values);
            if(dpi==203)Console.WriteLine("ANONYMOUS_PACKAGING_203="+Convert.ToBase64String(print.Png));
            Check(LabelChecks.Decode(print.Raster,BarcodeFormat.CODE_128)==values[LogisticsCode.PayloadField],"Packaging Code128 cannot decode at "+dpi);
            // ZXing.Net's full-page row search can miss a short barcode in a tall
            // ruled sheet. Scan its actual final-raster region as a physical scanner
            // would, retaining the generated quiet zones and all printed pixels.
            var ean=LabelChecks.Decode(print.Raster,BarcodeFormat.EAN_13)??LabelChecks.Decode(BarcodeRegion(doc,profile,print.Raster,"EAN13_1_ОБР_У180"),BarcodeFormat.EAN_13);
            Check(ean==values["EAN13"],"Packaging EAN13 cannot decode at "+dpi);
            string? output=Environment.GetEnvironmentVariable("PACKLABELLING_PREVIEW_DIRECTORY");
            if(output is not null){Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,$"packaging-{dpi}.png"),print.Png);File.WriteAllBytes(Path.Combine(output,"packaging-unfilled.png"),preview.Png);}
        }
    }
    private static MonochromeRaster BarcodeRegion(MxlDocument doc,LabelProfile profile,MonochromeRaster source,string name) {
        var drawing=doc.Drawings.Single(d=>d.Id==doc.NamedItems.Single(n=>n.Name==name).DrawingId);
        var range=doc.Merges.First(r=>r.Contains(drawing.BeginRow,drawing.BeginColumn)&&r.Contains(drawing.EndRow,drawing.EndColumn));
        double margin=profile.MarginMm*profile.Dpi/25.4;
        double scale=Math.Min((source.Width-2*margin)/doc.WidthQuarterPoints,(source.Height-2*margin)/doc.HeightQuarterPoints);
        double ox=(source.Width-doc.WidthQuarterPoints*scale)/2,oy=(source.Height-doc.HeightQuarterPoints*scale)/2;
        int left=(int)Math.Ceiling(ox+doc.ColumnPositions[range.Left]*scale+1),top=(int)Math.Ceiling(oy+doc.RowPositions[range.Top]*scale+1);
        int right=(int)Math.Floor(ox+doc.ColumnPositions[range.Right+1]*scale-1),bottom=(int)Math.Floor(oy+doc.RowPositions[range.Bottom+1]*scale-1);
        int w=right-left,h=bottom-top;var result=new MonochromeRaster(w,h,new byte[(w+7)/8*h]);
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)if(source.Black(left+x,top+y))result.Data[y*result.Stride+x/8]|=(byte)(0x80>>(x%8));
        return result;
    }
}
