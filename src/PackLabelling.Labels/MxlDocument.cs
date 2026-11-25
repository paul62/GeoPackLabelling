namespace PackLabelling.Labels;

public sealed record MxlCell(int Row,int Column,int Format,string Text);
public sealed record MxlRow(int Index,int Format,IReadOnlyList<MxlCell> Cells);
public sealed record MxlFont(string Family,float Points,bool Bold,bool Italic);
public sealed record MxlLine(int Style,int Width);
public sealed record MxlRange(int Left,int Top,int Right,int Bottom) {
    public bool Contains(int row,int col)=>row>=Top && row<=Bottom && col>=Left && col<=Right;
}
public sealed record MxlDrawing(int Id,int Format,int Picture,int SizeMode,int BeginColumn,int BeginRow,
    int BeginColumnOffset,int BeginRowOffset,int EndColumn,int EndRow,int EndColumnOffset,int EndRowOffset);
public sealed record MxlNamedItem(string Name,int? DrawingId,MxlRange? Range);

public sealed class MxlFormat {
    internal readonly Dictionary<int,long> Values=[];
    public long Get(int bit,long fallback=0)=>Values.GetValueOrDefault(bit,fallback);
    public bool Has(int bit)=>Values.ContainsKey(bit);
    internal static MxlFormat Parse(MxlNode node) {
        var a=node.List;ulong mask=checked((ulong)a[0].Number);int position=1;var result=new MxlFormat();
        for(int bit=0;bit<64;bit++)if((mask&(1UL<<bit))!=0) {
            if(position>=a.Count)throw new InvalidDataException("Оборванный формат MXL.");
            result.Values.Add(bit,a[position++].Number);
        }
        if(position!=a.Count)throw new InvalidDataException("Лишние значения формата MXL.");
        return result;
    }
}

public sealed class MxlDocument {
    public IReadOnlyList<string> Warnings {get;private set;}=[];
    public IReadOnlyList<int?> Colors {get;private set;}=[];
    public IReadOnlyList<MxlRow> Rows {get;private set;}=[];
    public int ColumnCount {get;private set;}
    public int RowCount {get;private set;}
    public IReadOnlyList<MxlFormat> Formats {get;private set;}=[];
    public IReadOnlyList<MxlFont> Fonts {get;private set;}=[];
    public IReadOnlyList<MxlLine> Lines {get;private set;}=[];
    public IReadOnlyList<MxlDrawing> Drawings {get;private set;}=[];
    public IReadOnlyList<MxlRange> Merges {get;private set;}=[];
    public IReadOnlyList<MxlNamedItem> NamedItems {get;private set;}=[];
    public IReadOnlyList<byte[]> Pictures {get;private set;}=[];
    public double[] ColumnPositions {get;private set;}=[];
    public double[] RowPositions {get;private set;}=[];
    public double WidthQuarterPoints=>ColumnPositions[^1];
    public double HeightQuarterPoints=>Math.Max(RowPositions[^1],Drawings.Count==0?0:Drawings.Max(d=>RowPositions[d.EndRow]+d.EndRowOffset));

    public static MxlDocument Load(byte[] bytes) {
        try{return Parse(MxlSyntax.Read(bytes));}
        catch(Exception e)when(e is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or FormatException) {
            throw new InvalidDataException("Повреждённая структура MXL.",e);
        }
    }

    private static MxlDocument Parse(MxlNode root) {
        var doc=new MxlDocument();var cursor=new Cursor(root.List);cursor.Skip(4);
        var defaults=MxlFormat.Parse(cursor.Next());
        var lineList=cursor.Next().List;int lineCount=Bound(lineList[0].Int,1,128,"линий");
        var lines=new List<MxlLine>();
        if(lineList.Count!=1+lineCount*3)throw new InvalidDataException("Неизвестная палитра линий MXL.");
        for(int i=0;i<lineCount;i++) {
            var a=lineList[2+i*3].List;
            if(a.Count!=8)throw new InvalidDataException("Неизвестная линия MXL.");
            lines.Add(new(a[3].Int,a[4].Int));
        }
        doc.Lines=lines;cursor.Int();
        for(int i=0;i<6;i++) {
            var header=cursor.Next().List;
            bool empty=header.Count==2&&header[0].Int==0&&header[1].Int==0;
            bool defaultsOnly=header.Count==4&&header[0].Int==16&&header[1].Int is 1 or 2&&header[2].List.Count==2&&header[2].List[0].Int==1&&header[2].List[1].Int==0&&header[3].Int==0;
            if(!empty&&!defaultsOnly)throw new InvalidDataException("Колонтитул MXL содержит неподдерживаемое содержимое; его нельзя пропустить при печати.");
        }
        cursor.Skip(2);
        int rowRecords=Bound(cursor.Int(),1,512,"строк");var rows=new List<MxlRow>();
        var coordinates=new HashSet<(int,int)>();
        for(int i=0;i<rowRecords;i++) {
            int row=Bound(cursor.Int(),0,511,"номера строки"),format=cursor.Int(),count=Bound(cursor.Int(),0,128,"ячеек");
            if(rows.Any(r=>r.Index==row))throw new InvalidDataException("Повторная строка MXL.");
            var cells=new List<MxlCell>();
            for(int j=0;j<count;j++) {
                int col=Bound(cursor.Int(),0,127,"номера колонки");var a=cursor.Next().List;
                if(!coordinates.Add((row,col)))throw new InvalidDataException("Повторная ячейка MXL.");
                int mask=a[0].Int;
                if(mask is not (0 or 16) || a.Count!=(mask==0?2:4))
                    throw new InvalidDataException("Поддерживаются текст и параметры ячеек MXL без OLE, формул и примечаний.");
                string text=mask==16?LocalText(a[2]):"";
                if(mask==16 && a[3].Int!=0)throw new InvalidDataException("Форматированный текст MXL не поддерживается.");
                cells.Add(new(row,col,a[1].Int,text));
            }
            rows.Add(new(row,format,cells));
        }
        doc.Rows=rows;
        var columns=cursor.Next().List;
        doc.ColumnCount=Bound(columns[0].Int,1,128,"колонок");
        int defaultColumnFormat=columns[1].Int,colRecords=Bound(columns[3].Int,0,128,"форматов колонок");
        if(columns.Count!=4+colRecords*2)throw new InvalidDataException("Неизвестный набор колонок MXL.");
        var columnFormats=new Dictionary<int,int>();
        for(int i=0;i<colRecords;i++)columnFormats.Add(Bound(columns[4+i*2].Int,0,doc.ColumnCount-1,"колонки"),columns[5+i*2].Int);
        doc.RowCount=Bound(cursor.Int(),1,512,"высоты таблицы");
        if(cursor.Int()!=0 || cursor.Int()!=0)throw new InvalidDataException("Несколько наборов колонок MXL пока не поддерживаются.");
        cursor.Int();int drawingCount=Bound(cursor.Int(),0,128,"рисунков");var drawings=new List<MxlDrawing>();
        for(int i=0;i<drawingCount;i++) {
            var a=cursor.Next().List;
            if(a.Count!=14 || a[1].Int!=5 || a[0].List.Count!=2 || a[0].List[0].Int!=0 || a[13].Int!=0)
                throw new InvalidDataException("Поддерживаются только встроенные растровые рисунки MXL без автоподбора размера.");
            drawings.Add(new(a[10].Int,a[0].List[1].Int,a[11].Int,a[12].Int,a[2].Int,a[3].Int,a[4].Int,a[5].Int,
                a[6].Int,a[7].Int,a[8].Int,a[9].Int));
        }
        doc.Drawings=drawings;
        if(cursor.Int()!=0 || cursor.Int()!=0)throw new InvalidDataException("Группировки MXL не поддерживаются.");
        cursor.Skip(2);
        var merges=cursor.Next().List;int mergeCount=Bound(merges[0].Int,0,4096,"объединений");
        if(merges.Count!=mergeCount+1)throw new InvalidDataException("Повреждены объединения MXL.");
        var ranges=new List<MxlRange>();var unmerges=new List<(MxlRange Range,int Axis)>();
        foreach(var node in merges.Skip(1)) {
            var a=node.List;if(a.Count!=5)throw new InvalidDataException("Неизвестное объединение MXL.");
            if(a[4].Int==0)ranges.Add(Range(a));
            else if(a[4].Int is 1 or 2)unmerges.Add((Range(a),a[4].Int));
            else throw new InvalidDataException("Неизвестный вид объединения MXL.");
        }
        // These two blocks are row/column-wide merges. Flags 1/2 above are
        // exceptions to them, not obsolete edit history.
        var rowMerges=cursor.Next();var columnMerges=cursor.Next();
        doc.Merges=MxlMergeResolver.Resolve(doc.ColumnCount,doc.RowCount,ranges,unmerges,rowMerges,columnMerges);
        var named=cursor.Next().List;int namedCount=Bound(named[0].Int,0,256,"имён");
        if(named.Count!=namedCount*2+1)throw new InvalidDataException("Повреждены именованные области MXL.");
        var names=new List<MxlNamedItem>();
        for(int i=0;i<namedCount;i++) {
            string name=named[1+i*2].Text;var a=named[2+i*2].List;
            if(a[0].Int==2 && a.Count==3)names.Add(new(name,a[1].Int,null));
            else if(a[0].Int==1 && a.Count==3 && a[1].List.Count==6 && a[1].List[0].Int==3)
                names.Add(new(name,null,Range(a[1].List.Skip(1).ToArray())));
            else throw new InvalidDataException("Неизвестный тип именованной области MXL.");
        }
        var existing=drawings.Select(d=>d.Id).ToHashSet();
        var stale=names.Where(n=>n.DrawingId is {} id&&!existing.Contains(id)).ToArray();
        doc.Warnings=stale.Select(n=>"Имя «"+n.Name+"» ссылается на удалённый рисунок и не используется.").ToArray();
        doc.NamedItems=names.Where(n=>n.DrawingId is null||existing.Contains(n.DrawingId.Value)).ToArray();
        cursor.Skip(13);int formatCount=Bound(cursor.Int(),1,4096,"форматов");
        var formats=new List<MxlFormat>{defaults};
        for(int i=0;i<formatCount;i++)formats.Add(MxlFormat.Parse(cursor.Next()));doc.Formats=formats;
        int fontCount=Bound(cursor.Int(),1,128,"шрифтов");var fonts=new List<MxlFont>();
        for(int i=0;i<fontCount;i++) {
            var a=cursor.Next().List;
            if(a.Count!=19 || a[0].Int!=7 || a[1].Int!=0 || !a[16].Quoted || a[18].Int!=100 || a[9].Int!=0 || a[10].Int!=0)
                throw new InvalidDataException("Поддерживаются абсолютные шрифты MXL без подчёркивания, зачёркивания и изменения масштаба.");
            float points=a[3].Int/10f;
            if(points is < 4 or > 72)throw new InvalidDataException("Размер шрифта MXL вне диапазона 4..72 pt.");
            fonts.Add(new(a[16].Text,points,a[7].Int>=600,a[8].Int!=0));
        }
        doc.Fonts=fonts;
        // Number format, value type and control type pools are unsupported for this text layout.
        for(int i=0;i<3;i++)if(cursor.Int()!=0)throw new InvalidDataException("Числовые форматы и элементы управления MXL не поддерживаются.");
        int paletteCount=Bound(cursor.Int(),0,256,"цветов");
        var colors=new List<int?>();
        for(int i=0;i<paletteCount;i++) {
            var color=cursor.Next().List;
            if(color.Count!=3||color[0].Int!=3||color[2].List.Count!=1)throw new InvalidDataException("Неизвестная палитра MXL.");
            if(color[1].Int==0&&color[2].List[0].Int is >=0 and <=0xffffff)colors.Add(color[2].List[0].Int);
            else if(color[1].Int==3&&color[2].List[0].Int is -1 or -3)colors.Add(null);
            else throw new InvalidDataException("Неизвестный цвет MXL.");
        }
        doc.Colors=colors;
        int pictureCount=Bound(cursor.Int(),0,128,"картинок");var pictures=new List<byte[]>();
        for(int i=0;i<pictureCount;i++) {
            var a=cursor.Next().List;
            if(a.Count!=10 || a[0].Int!=4 || a[7].List.Count!=1 || a[7].List[0].List.Count!=1)
                throw new InvalidDataException("Неизвестное изображение MXL.");
            string base64=a[7].List[0].List[0].Text;
            if(!base64.StartsWith("#base64:",StringComparison.Ordinal))throw new InvalidDataException("Изображение MXL не встроено в файл.");
            pictures.Add(Convert.FromBase64String(base64[8..]));
        }
        doc.Pictures=pictures;
        doc.ValidateAndPosition(defaultColumnFormat,columnFormats);
        return doc;
    }

    public MxlFormat Format(int index)=>index>=0 && index<Formats.Count?Formats[index]:throw new InvalidDataException("Ссылка на отсутствующий формат MXL.");
    public long CellValue(MxlCell cell,int bit,long fallback=0) {
        return TryCellValue(cell,bit,out var value)?value:fallback;
    }
    public bool TryCellValue(MxlCell cell,int bit,out long value) {
        var row=Rows.Single(r=>r.Index==cell.Row);
        var format=Format(cell.Format);if(format.Has(bit)){value=format.Get(bit);return true;}
        format=Format(row.Format);if(format.Has(bit)){value=format.Get(bit);return true;}
        format=Format(0);if(format.Has(bit)){value=format.Get(bit);return true;}
        value=0;return false;
    }
    public MxlRange CellRange(MxlCell c)=>Merges.FirstOrDefault(m=>m.Contains(c.Row,c.Column))??new(c.Column,c.Row,c.Column,c.Row);
    private void ValidateAndPosition(int defaultColumnFormat,Dictionary<int,int> columnFormats) {
        ColumnPositions=new double[ColumnCount+1];RowPositions=new double[RowCount+1];
        for(int col=0;col<ColumnCount;col++) {
            var f=Format(columnFormats.GetValueOrDefault(col,defaultColumnFormat));
            long width=f.Get(7,Format(0).Get(7,72));
            if(width is < 1 or > 4096)throw new InvalidDataException("Неверная ширина колонки MXL.");
            ColumnPositions[col+1]=ColumnPositions[col]+width*21d/8d;
        }
        for(int row=0;row<RowCount;row++) {
            int index=Rows.SingleOrDefault(r=>r.Index==row)?.Format??0;
            long height=Format(index).Get(6,45);
            if(height is < 1 or > 4096 || Format(index).Get(17)!=0)throw new InvalidDataException("Требуется фиксированная видимая высота строки MXL.");
            RowPositions[row+1]=RowPositions[row]+height;
        }
        foreach(var row in Rows) {
            if(row.Index>=RowCount)throw new InvalidDataException("Строка за пределами MXL.");Format(row.Format);
            foreach(var c in row.Cells) {
                if(c.Column>=ColumnCount)throw new InvalidDataException("Ячейка за пределами MXL.");
                Format(c.Format);
                if(CellValue(c,0)>=Fonts.Count || CellValue(c,0)<0 || CellValue(c,17)!=0 || CellValue(c,18) is not (0 or 900 or 1800 or 2700 or -900 or -1800 or -2700) || CellValue(c,35)!=0)
                    throw new InvalidDataException("Неподдерживаемый шрифт, поворот или рисунок в ячейке MXL.");
                if(!ValidColor(CellValue(c,10)) || CellValue(c,11)!=0 || !ValidColor(CellValue(c,12,255)))
                    throw new InvalidDataException("Неизвестный цвет или узор заливки MXL.");
                if(CellValue(c,8) is not (0 or 2 or 5 or 6) || CellValue(c,9) is not (0 or 8 or 24))
                    throw new InvalidDataException("Неподдерживаемое выравнивание текста MXL.");
                for(int bit=1;bit<=4;bit++)if(TryCellValue(c,bit,out var line)&&(line<0||line>=Lines.Count))
                    throw new InvalidDataException("Неверная рамка ячейки MXL.");
            }
        }
        foreach(var m in Merges)ValidateRange(m);
        foreach(var n in NamedItems)if(n.Range is not null)ValidateRange(n.Range);
        foreach(var d in Drawings) {
            var format=Format(d.Format);
            if(format.Has(1)&&(format.Get(1)<0||format.Get(1)>=Lines.Count))throw new InvalidDataException("Неверная рамка рисунка MXL.");
            if(d.Picture<1 || d.Picture>Pictures.Count || d.SizeMode is not (0 or 1 or 2) || d.BeginColumn<0 || d.EndColumn>=ColumnCount ||
                d.BeginRow<0 || d.EndRow>=RowCount)throw new InvalidDataException("Неподдерживаемая геометрия рисунка MXL.");
        }
    }
    private bool ValidColor(long index)=>index is 0 or 255||index>=0&&index<Colors.Count;
    public uint Color(long index,bool background=false) {
        int? value=index>=0&&index<Colors.Count?Colors[(int)index]:null;
        if(value is not {} rgb)return background?0xffffffff:0xff000000;
        return 0xff000000u|((uint)(rgb&255)<<16)|(uint)(rgb&0xff00)|((uint)rgb>>16);
    }
    private void ValidateRange(MxlRange r) {
        if(r.Left<0 || r.Top<0 || r.Right>=ColumnCount || r.Bottom>=RowCount || r.Right<r.Left || r.Bottom<r.Top)
            throw new InvalidDataException("Область выходит за пределы MXL.");
    }
    private static string LocalText(MxlNode n) {
        var a=n.List;
        // 1C serializes a deliberately empty cell as a localized string with zero entries.
        if(a.Count==2&&a[0].Int==1&&a[1].Int==0)return "";
        if(a.Count!=3 || a[0].Int!=1 || a[1].Int!=1 || a[2].List.Count!=2)
            throw new InvalidDataException("Поддерживается один язык текста MXL.");
        return a[2].List[1].Text.Replace("\r\n","\n");
    }
    private static MxlRange Range(IReadOnlyList<MxlNode> a)=>new(a[0].Int,a[1].Int,a[2].Int,a[3].Int);
    private static int Bound(int value,int min,int max,string field)=>value>=min && value<=max?value:throw new InvalidDataException("Неверное количество "+field+" MXL.");
    private sealed class Cursor(IReadOnlyList<MxlNode> nodes) {
        private int _position;
        public MxlNode Next()=>_position<nodes.Count?nodes[_position++]:throw new InvalidDataException("Оборванный раздел MXL.");
        public int Int()=>Next().Int;
        public void Skip(int count){for(int i=0;i<count;i++)Next();}
    }
}
