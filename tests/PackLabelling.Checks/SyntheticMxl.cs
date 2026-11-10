using System.Text;
using SkiaSharp;

// Entirely synthetic interoperability fixture. Does not read or embed the user's private MXL,
// company artwork, addresses, or original cell contents. Reproduced at test time, not uploaded as a blob.
internal static class SyntheticMxl {
    private static string Q(string s)=>"\""+s.Replace("\"","\"\"")+"\"";
    private static string Group(params object[] values)=>"{"+string.Join(',',values)+"}";
    public static byte[] Create(bool borderRegression=false,bool wideMergeRegression=false) {
        const string nil="00000000-0000-0000-0000-000000000000";
        var root=new List<object>{8,1,11,Group(Q("#"),Q(""),1,1,Q("#"),Q("Default"),Q("Default"),0),Group(129,0,48)};
        string line(int style)=>Group(4,0,Group(0),style,1,0,"f527dc88-1d39-40b3-bcbb-d98b690ead68",0);
        root.Add(Group(2,1,line(0),0,1,line(1),0));root.Add(0);
        for(int i=0;i<6;i++)root.Add(Group(0,0));root.Add(1);root.Add(2);root.Add(12);
        var rows=new Dictionary<int,List<(int Col,int Format,string Text)>>();
        void Cell(int row,int col,int format,string text) {
            if(!rows.TryGetValue(row,out var cells)){cells=[];rows.Add(row,cells);}cells.Add((col,format,text));
        }
        Cell(0,0,2,"[Номенклатура]");Cell(3,0,3,"НормативныйДокумент");Cell(4,0,3,"УникКод");
        string[] headers=["Дата","Партия","Масса 1 м²","Ш × Д","Площадь"];
        string[] fields=["ДатаВыпускаБезВека","НомерПартии","Масса1квм","РазмерРулона","ПлощадьРулона"];
        int[] cols=[0,2,5,7,9];for(int i=0;i<5;i++){Cell(6,cols[i],4,headers[i]);Cell(7,cols[i],3,fields[i]);}
        Cell(8,0,4,"Смена");Cell(8,2,3,"Бригада");Cell(8,4,4,"Макет \"TEST\"");Cell(11,4,4,"EXAMPLE");
        if(borderRegression)Cell(9,4,1,"");
        else if(wideMergeRegression)Cell(9,4,4,"");
        for(int row=0;row<12;row++) {
            var cells=rows.GetValueOrDefault(row)??[];root.Add(row);root.Add(1);root.Add(cells.Count);
            foreach(var c in cells){root.Add(c.Col);root.Add(Group(16,c.Format,Group(1,1,Group(Q("#"),Q(c.Text))),0));}
        }
        var columns=new List<object>{10,0,nil,10};for(int i=0;i<10;i++){columns.Add(i);columns.Add(5);}root.Add(Group(columns.ToArray()));
        root.Add(12);root.Add(0);root.Add(0);root.Add(3);root.Add(3);
        root.Add(Group(Group(0,6),5,6,0,8,8,9,5,118,64,1,1,2,0));
        root.Add(Group(Group(0,6),5,4,9,8,8,9,10,118,64,2,2,1,0));
        root.Add(Group(Group(0,6),5,0,9,8,8,2,11,118,64,3,3,2,0));
        root.Add(0);root.Add(0);root.Add(0);root.Add(0);
        var merges=new List<object>{wideMergeRegression?19:17,Group(0,0,5,2,0),Group(0,3,5,3,0),Group(0,4,5,5,0)};
        for(int row=6;row<=7;row++) {
            merges.Add(Group(0,row,1,row,0));merges.Add(Group(2,row,4,row,0));merges.Add(Group(5,row,6,row,0));merges.Add(Group(7,row,8,row,0));
        }
        merges.Add(Group(0,8,1,8,0));merges.Add(Group(2,8,3,8,0));merges.Add(Group(4,8,9,8,0));
        merges.Add(Group(4,11,9,11,0));merges.Add(Group(0,9,3,9,0));merges.Add(Group(0,10,3,10,0));
        if(wideMergeRegression) {
            merges.Add(Group(0,9,3,10,1)); // undo row-wide merge under existing horizontal cells
            merges.Add(Group(4,6,5,8,2)); // undo column-wide merge in the header rows
        }
        root.Add(Group(merges.ToArray()));
        root.Add(wideMergeRegression?Group(1,Group(-1,9,-1,10,0)):Group(0));
        root.Add(wideMergeRegression?Group(1,Group(4,-1,5,-1,0,nil)):Group(0));
        root.Add(Group(3,Q("QRкод1"),Group(2,1,0),Q("EAN13_Доп_0_ОБР_У0"),Group(2,2,0),
            Q("EAN13_Доп_0_ОБР_У0_text"),Group(1,Group(3,4,11,9,11,nil),0)));
        root.Add(Q(""));root.Add(Group(Group(0,0)));root.Add(Group(0,-1,-1,-1,-1,nil));for(int i=0;i<10;i++)root.Add(0);
        root.Add(6);
        root.Add(Group(65,0,72)); // row: font 0, height 18 points
        root.Add(Group(49921,0,6,24,3,2)); // template text
        root.Add(Group(49921,0,6,24,3,1)); // parameter
        root.Add(Group(17153,0,6,24,3)); // static centered text
        root.Add(Group(128,48));root.Add(Group(2,0)); // column width, drawing without border
        root.Add(1);root.Add(Group(7,0,0,80,0,0,0,400,0,0,0,0,0,0,0,34,Q("Arial"),1,100));
        root.Add(0);root.Add(0);root.Add(0);root.Add(0);root.Add(3);
        for(int i=0;i<3;i++)root.Add(Group(4,3,Group(0),Q(""),-1,-1,0,Group(Group("#base64:"+Convert.ToBase64String(Picture()))),0,Q("")));
        root.Add(0);root.Add(0);root.Add(Q(""));root.Add(0);
        byte[] body=Encoding.UTF8.GetBytes(Group(root.ToArray()));
        byte[] header=[77,79,88,67,69,76,0,8,0,1,0,11,0,239,187,191];return header.Concat(body).ToArray();
    }
    private static byte[] Picture() {
        using var bitmap=new SKBitmap(32,32);using(var canvas=new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);using var pen=new SKPaint{Color=SKColors.Black,Style=SKPaintStyle.Stroke,StrokeWidth=2};
            canvas.DrawRect(3,3,26,26,pen);canvas.DrawLine(3,3,29,29,pen);canvas.DrawLine(3,29,29,3,pen);
        }
        using var image=SKImage.FromBitmap(bitmap);using var png=image.Encode(SKEncodedImageFormat.Png,100);return png.ToArray();
    }
}
