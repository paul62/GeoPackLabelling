using System.Text.RegularExpressions;
using PackLabelling.Contracts;
using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

namespace PackLabelling.Labels;

public sealed record LabelConversion(byte[] Prn,byte[] Png,MonochromeRaster Raster,IReadOnlyList<string> Warnings,double Scale);

public sealed class MxlConverter {
    public LabelConversion Convert(MxlDocument document,LabelProfile profile,IReadOnlyDictionary<string,string> values,CancellationToken ct=default,bool includePreview=true,bool previewOnly=false,IReadOnlySet<int>? hiddenDrawings=null,IReadOnlySet<string>? optionalTextFields=null) {
        profile.Validate();if(!previewOnly)profile.ValidateNames(document);ct.ThrowIfCancellationRequested();
        string qrProtection=profile.QrErrorCorrection;
        if(!string.IsNullOrWhiteSpace(profile.QrErrorCorrectionField)&&values.TryGetValue(profile.QrErrorCorrectionField,out var protection)&&!string.IsNullOrWhiteSpace(protection)) {
            qrProtection=protection.Trim();
            if(qrProtection is not ("L" or "M" or "Q" or "H"))throw new InvalidDataException("Поле ERP «"+profile.QrErrorCorrectionField+"» должно содержать L, M, Q или H.");
        }
        string[] missing=profile.RequiredFields(document).Where(f=>!values.TryGetValue(f,out var v) || ((!previewOnly||hiddenDrawings is null)&&string.IsNullOrWhiteSpace(v)&&optionalTextFields?.Contains(f)!=true)).ToArray();
        if(missing.Length!=0)throw new InvalidDataException("Не заполнены поля макета: "+string.Join(", ",missing));
        if(values.Count>128 || values.Any(v=>v.Value is null || v.Value.Length>2048) || values.Sum(v=>v.Value.Length)>65536)
            throw new InvalidDataException("Данные макета превышают допустимый размер.");
        int width=(int)Math.Round(profile.WidthMm*profile.Dpi/25.4),height=(int)Math.Round(profile.HeightMm*profile.Dpi/25.4);
        float margin=(float)(profile.MarginMm*profile.Dpi/25.4);
        float qpScale=(float)Math.Min((width-2*margin)/document.WidthQuarterPoints,(height-2*margin)/document.HeightQuarterPoints);
        double physicalScale=qpScale*288/profile.Dpi;
        float originX=(float)((width-document.WidthQuarterPoints*qpScale)/2),originY=(float)((height-document.HeightQuarterPoints*qpScale)/2);
        var warnings=new HashSet<string>(document.Warnings,StringComparer.Ordinal);
        using var fonts=new MxlFontResolver();
        using var bitmap=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        using(var canvas=new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            SKRect Area(MxlRange range)=>new(originX+(float)document.ColumnPositions[range.Left]*qpScale,
                originY+(float)document.RowPositions[range.Top]*qpScale,
                originX+(float)document.ColumnPositions[range.Right+1]*qpScale,
                originY+(float)document.RowPositions[range.Bottom+1]*qpScale);
            // Paint every background first. A following cell's fill must never erase a
            // neighbouring one-pixel border (including borders of merged cells).
            foreach(var row in document.Rows)foreach(var cell in row.Cells) {
                var range=document.CellRange(cell);
                if(cell.Row!=range.Top||cell.Column!=range.Left)continue;
                using var fill=new SKPaint{Color=new SKColor(document.Color(document.CellValue(cell,12,255),background:true))};
                canvas.DrawRect(Area(range),fill);
            }
            foreach(var row in document.Rows) {
                ct.ThrowIfCancellationRequested();
                foreach(var cell in row.Cells) {
                    var range=document.CellRange(cell);
                    if(cell.Row!=range.Top || cell.Column!=range.Left)continue;
                    var rect=Area(range);
                    DrawBorders(canvas,rect,document,cell,qpScale);
                    string text=CellText(document,profile,cell,values);
                    if(text.Length==0)continue;
                    var spec=document.Fonts[(int)document.CellValue(cell,0)];
                    var face=fonts.Get(spec);
                    if(face is null)throw new InvalidDataException("Не найден шрифт: "+spec.Family);
                    if(!MxlFontResolver.IsOriginal(spec,face)) {
                        string warning=$"Шрифт {spec.Family} заменён на {face.FamilyName}.";
                        if(!profile.AllowFontSubstitution)throw new InvalidDataException(warning+" Установите исходный шрифт или явно разрешите замену для проверки.");
                        warnings.Add(warning);
                    }
                    float size=spec.Points*4*qpScale;
                    WithRotation(canvas,rect,(int)document.CellValue(cell,18)/10,area=>
                        DrawText(canvas,text,area,face,size,profile.MinimumFontPoints*4*qpScale,
                        document.CellValue(cell,8),document.CellValue(cell,9),document.CellValue(cell,14)==3,warnings,new SKColor(document.Color(document.CellValue(cell,10))),qpScale));
                }
            }
            foreach(var drawing in document.Drawings) {
                if(previewOnly&&hiddenDrawings?.Contains(drawing.Id)==true)continue;
                ct.ThrowIfCancellationRequested();
                var rect=new SKRect(originX+(float)(document.ColumnPositions[drawing.BeginColumn]+drawing.BeginColumnOffset)*qpScale,
                    originY+(float)(document.RowPositions[drawing.BeginRow]+drawing.BeginRowOffset)*qpScale,
                    originX+(float)(document.ColumnPositions[drawing.EndColumn]+drawing.EndColumnOffset)*qpScale,
                    originY+(float)(document.RowPositions[drawing.EndRow]+drawing.EndRowOffset)*qpScale);
                if(rect.Width<=0 || rect.Height<=0 || rect.Left<0 || rect.Top<0 || rect.Right>width || rect.Bottom>height)
                    throw new InvalidDataException("Рисунок выходит за границы страницы: "+drawing.Id);
                var name=document.NamedItems.SingleOrDefault(n=>n.DrawingId==drawing.Id)?.Name;
                if(name is not null && profile.Barcodes.TryGetValue(name,out var binding)) {
                    if(binding.UseCellBounds) {
                        var range=document.Merges.FirstOrDefault(r=>r.Contains(drawing.BeginRow,drawing.BeginColumn)&&r.Contains(drawing.EndRow,drawing.EndColumn))
                            ??throw new InvalidDataException("Для кода «"+name+"» не найдена объединённая ячейка.");
                        rect=Area(range);rect.Inflate(-0.5f,-0.5f);
                    }
                    WithRotation(canvas,rect,binding.Rotation,area=>DrawBarcode(canvas,area,binding,values[binding.Field],qrProtection,profile.QrQuietZoneModules));
                }
                else {
                    DrawPicture(canvas,rect,document,drawing,qpScale,profile.PictureDpi);
                }
            }
        }
        var raster=Rotate(ToRaster(bitmap),profile.Rotation);ct.ThrowIfCancellationRequested();
        byte[] png=includePreview||profile.Language=="WindowsDriver"?ToPng(raster):[];
        // WindowsDriver sends a verified PNG to GDI; it never invokes printer-language encoding.
        byte[] payload=profile.Language=="WindowsDriver"?png:PrinterRaster.Encode(raster,profile.Language);
        return new(payload,includePreview?png:[],raster,warnings.Order(StringComparer.Ordinal).ToArray(),physicalScale);
    }

    private static string CellText(MxlDocument document,LabelProfile profile,MxlCell cell,IReadOnlyDictionary<string,string> values) {
        foreach(var binding in profile.NamedTextFields) {
            var range=document.NamedItems.Single(n=>n.Name==binding.Key).Range!;
            if(range.Top==cell.Row && range.Left==cell.Column)return values[binding.Value];
        }
        if(cell.Text.Length==0)return "";
        return document.CellValue(cell,15) switch {
            1=>values[cell.Text],
            2=>Regex.Replace(cell.Text,@"\[([^\[\]]+)\]",m=>values[m.Groups[1].Value]),
            0=>cell.Text,
            _=>throw new InvalidDataException("Неизвестный тип заполнения ячейки MXL.")
        };
    }
    private static void DrawBorders(SKCanvas canvas,SKRect r,MxlDocument d,MxlCell c,float scale) {
        for(int side=1;side<=4;side++) {
            // No attribute means no border; palette slot zero may itself be solid.
            if(!d.TryCellValue(c,side,out var index))continue;
            var line=d.Lines[(int)index];if(line.Style==0)continue;
            if(line.Style is not (1 or 2))throw new InvalidDataException($"Неподдерживаемый тип линии MXL: {line.Style}, строка {c.Row+1}, колонка {c.Column+1}.");
            // The line's thickness is in points, while cell geometry is in
            // quarter-points. 1C reference PDFs contain ~1 pt / ~2 pt bars.
            using var paint=new SKPaint{Color=SKColors.Black,IsAntialias=false,Style=SKPaintStyle.Stroke,StrokeWidth=Math.Max(1,line.Width*4*scale)};
            // MXL line kind 2 is dotted. Keep the gaps in the print raster too;
            // silently replacing it with a solid stroke changes the source layout.
            using var dots=line.Style==2?SKPathEffect.CreateDash([paint.StrokeWidth,2*paint.StrokeWidth],0):null;
            paint.PathEffect=dots;
            // A cell border occupies the strip to the right/below its grid
            // coordinate in 1C output. Centering a pen on that coordinate shifts
            // every edge by half its thickness and shortens the outer corners.
            float half=paint.StrokeWidth/2,tail=paint.StrokeWidth;
            if(line.Style==1) {
                // Solid borders in the reference PDF are filled strips. Draw
                // those directly to avoid a stroked path's pixel-grid snapping.
                paint.Style=SKPaintStyle.Fill;
                var strip=side switch {
                    1=>new SKRect(r.Left,r.Top,r.Left+tail,r.Bottom+tail),
                    2=>new SKRect(r.Left,r.Top,r.Right+tail,r.Top+tail),
                    3=>new SKRect(r.Right,r.Top,r.Right+tail,r.Bottom+tail),
                    _=>new SKRect(r.Left,r.Bottom,r.Right+tail,r.Bottom+tail)
                };
                canvas.DrawRect(strip,paint);continue;
            }
            switch(side) {
                case 1:canvas.DrawLine(r.Left+half,r.Top,r.Left+half,r.Bottom+tail,paint);break;
                case 2:canvas.DrawLine(r.Left,r.Top+half,r.Right+tail,r.Top+half,paint);break;
                case 3:canvas.DrawLine(r.Right+half,r.Top,r.Right+half,r.Bottom+tail,paint);break;
                case 4:canvas.DrawLine(r.Left,r.Bottom+half,r.Right+tail,r.Bottom+half,paint);break;
            }
        }
    }
    private static void DrawText(SKCanvas canvas,string text,SKRect rect,SKTypeface face,float initialSize,float minimum,
        long horizontal,long vertical,bool wrap,HashSet<string> warnings,SKColor color,float qpScale) {
        // 1C uses a physical cell inset; it does not grow with the chosen font.
        float padding=6*qpScale;
        // Centered spreadsheet text can use the full cell width. Applying both
        // side indents there rejects identifiers that fit the original layout.
        if(horizontal!=6)rect.Inflate(-padding,0);
        if(rect.Width<=0 || rect.Height<=0)throw new InvalidDataException("Недостаточно места для текста: "+text);
        using var font=new SKFont(face,initialSize){Edging=SKFontEdging.Alias,Subpixel=false};
        using var paint=new SKPaint{Color=color,IsAntialias=false};
        List<string> lines=[];float lineHeight=0,inkTop=0,totalHeight=0;
        float lower=Math.Min(initialSize,minimum);
        while(true) {
            lines=Wrap(text,font,rect.Width,wrap);inkTop=0;float inkBottom=0,maxWidth=0;
            foreach(string line in lines) {
                float advance=font.MeasureText(line,out var bounds);
                inkTop=Math.Min(inkTop,bounds.Top);inkBottom=Math.Max(inkBottom,bounds.Bottom);
                maxWidth=Math.Max(maxWidth,Math.Max(advance,bounds.Right)-Math.Min(0,bounds.Left));
            }
            float inkHeight=inkBottom-inkTop;
            if(inkHeight==0){inkHeight=font.Size*0.7f;inkTop=-inkHeight;}
            // Fit visible ink, but align baselines using the face's line metrics.
            // Centering each word's ink independently makes headers with/without
            // descenders jump vertically, unlike a 1C spreadsheet row.
            var metrics=font.Metrics;
            lineHeight=metrics.Descent-metrics.Ascent+metrics.Leading;
            if(!float.IsFinite(lineHeight)||lineHeight<=0)throw new InvalidDataException("Некорректные метрики шрифта MXL.");
            totalHeight=inkHeight+(lines.Count-1)*lineHeight;
            if(totalHeight<=rect.Height && maxWidth<=rect.Width)break;
            if(font.Size<=lower+0.01f)throw new InvalidDataException("Текст не помещается в макет: "+text);
            font.Size=Math.Max(lower,font.Size*0.95f);
        }
        if(font.Size<initialSize*0.8f)warnings.Add("Часть текста уменьшена более чем на 20%; проверьте предпросмотр.");
        var finalMetrics=font.Metrics;
        float blockHeight=finalMetrics.Descent-finalMetrics.Ascent+(lines.Count-1)*lineHeight;
        float top=vertical switch{24=>rect.MidY-blockHeight/2,8=>rect.Bottom-padding-blockHeight,_=>rect.Top+padding};
        float y=top-finalMetrics.Ascent;
        foreach(string line in lines) {
            float w=font.MeasureText(line);float x=horizontal switch{6=>rect.MidX-w/2,2=>rect.Right-w,_=>rect.Left};
            canvas.DrawText(line,x,y,SKTextAlign.Left,font,paint);y+=lineHeight;
        }
    }
    private static void WithRotation(SKCanvas canvas,SKRect rect,int rotation,Action<SKRect> draw) {
        if(rotation==0){draw(rect);return;}
        canvas.Save();try {
            canvas.Translate(rect.MidX,rect.MidY);
            // 1C positive text angle is counterclockwise; raster rotation uses clockwise below.
            canvas.RotateDegrees(-rotation);
            bool sideways=Math.Abs(rotation)%180==90;
            float w=sideways?rect.Height:rect.Width,h=sideways?rect.Width:rect.Height;
            draw(new(-w/2,-h/2,w/2,h/2));
        } finally {canvas.Restore();}
    }
    private static List<string> Wrap(string text,SKFont font,float width,bool wrap) {
        var result=new List<string>();
        foreach(string paragraph in text.Replace("\r\n","\n").Split('\n')) {
            if(!wrap){result.Add(paragraph);continue;}
            string line="";
            foreach(string word in paragraph.Split(' ',StringSplitOptions.RemoveEmptyEntries)) {
                string candidate=line.Length==0?word:line+" "+word;
                if(line.Length!=0 && font.MeasureText(candidate)>width){result.Add(line);line=word;}else line=candidate;
            }
            result.Add(line);
        }
        return result;
    }
    private static void DrawPicture(SKCanvas canvas,SKRect rect,MxlDocument document,MxlDrawing drawing,float qpScale,int pictureDpi) {
        byte[] bytes=document.Pictures[drawing.Picture-1];
        using var stream=new SKMemoryStream(bytes);
        using var codec=SKCodec.Create(stream)??throw new InvalidDataException("Неизвестный формат изображения MXL.");
        if(codec.Info.Width<=0 || codec.Info.Height<=0 || (long)codec.Info.Width*codec.Info.Height>4000000)
            throw new InvalidDataException("Встроенное изображение MXL слишком большое.");
        using var image=SKBitmap.Decode(bytes)??throw new InvalidDataException("Повреждено изображение MXL.");
        var format=document.Format(drawing.Format);
        var line=format.Has(1)?document.Lines[(int)format.Get(1)]:new MxlLine(1,1);
        if(line.Style is not (0 or 1 or 2))throw new InvalidDataException("Неподдерживаемый тип рамки рисунка MXL: "+line.Style);
        float stroke=line.Style==0?0:Math.Max(1,line.Width*4*qpScale);
        // 1C centers the frame on the object boundary and insets its bitmap by
        // half the frame width. An explicit palette entry with style 0 disables it.
        var content=rect;content.Inflate(-stroke/2,-stroke/2);
        if(content.Width<=0||content.Height<=0)throw new InvalidDataException("Рамка не оставляет места для рисунка MXL.");
        var clip=content;
        if(drawing.SizeMode is 0 or 2) {
            // Real-size pictures use an explicit source-pixel density. 120 DPI
            // reproduces the supplied 1C reference, independently of desktop DPI.
            // Proportional mode instead fits the complete image to the object.
            float scale=drawing.SizeMode==0?288f/pictureDpi*qpScale:Math.Min(content.Width/image.Width,content.Height/image.Height);
            float w=image.Width*scale,h=image.Height*scale;content=new(content.MidX-w/2,content.MidY-h/2,content.MidX+w/2,content.MidY+h/2);
        }
        using var paint=new SKPaint{IsAntialias=false};
        canvas.Save();try{canvas.ClipRect(clip);canvas.DrawBitmap(image,content,paint);}finally{canvas.Restore();}
        if(stroke>0) {
            using var border=new SKPaint{Color=SKColors.Black,IsAntialias=false,Style=SKPaintStyle.Stroke,StrokeWidth=stroke};
            using var dots=line.Style==2?SKPathEffect.CreateDash([stroke,2*stroke],0):null;
            border.PathEffect=dots;canvas.DrawRect(rect,border);
        }
    }
    private static void DrawBarcode(SKCanvas canvas,SKRect box,BarcodeBinding binding,string value,string qrErrorCorrection,int qrQuietZoneModules) {
        if(binding.Symbology=="Qr")QrRules.Validate(value);
        if(binding.Symbology=="Code128"&&binding.Field==LogisticsRules.PayloadField)LogisticsRules.Validate(value);
        if(binding.Symbology=="Ean13" && !ValidEan13(value))throw new InvalidDataException("EAN-13 должен содержать 13 цифр с правильной контрольной цифрой.");
        // ZXing.Net applies the 1D margin on EACH side. EAN-13 needs at least
        // 11 modules on the left and 7 on the right; use 11 symmetrically.
        var hints=new Dictionary<EncodeHintType,object>{{EncodeHintType.MARGIN,binding.Symbology=="Qr"?qrQuietZoneModules:11}};
        if(binding.Symbology=="Qr") {
            hints[EncodeHintType.CHARACTER_SET]="UTF-8";
            hints[EncodeHintType.ERROR_CORRECTION]=qrErrorCorrection switch {
                "L"=>ErrorCorrectionLevel.L,"M"=>ErrorCorrectionLevel.M,"Q"=>ErrorCorrectionLevel.Q,"H"=>ErrorCorrectionLevel.H,
                _=>throw new InvalidDataException("Неизвестный уровень защиты QR.")
            };
        }
        BitMatrix matrix=new MultiFormatWriter().encode(value,binding.Symbology switch{"Qr"=>BarcodeFormat.QR_CODE,"Ean13"=>BarcodeFormat.EAN_13,"Code128"=>BarcodeFormat.CODE_128,_=>throw new InvalidDataException("Неизвестный вид штрихкода.")},0,0,hints);
        if(binding.Symbology=="Qr") {
            // Fill the reserved square, rather than adding unused space from
            // rounding the entire symbol down to an integer module scale.
            // Snap each module edge to a device pixel; retain the configured
            // quiet zone supplied by the encoder and do not stretch the square.
            int size=Math.Min((int)Math.Floor(box.Right)-(int)Math.Ceiling(box.Left),
                (int)Math.Floor(box.Bottom)-(int)Math.Ceiling(box.Top));
            if(size/matrix.Width<2)throw new InvalidDataException($"Код {binding.Symbology} ({binding.Field}) слишком плотный для выбранных размеров и dpi: требуется не меньше 2 точек на модуль.");
            int x0=Math.Clamp((int)Math.Round(box.MidX-size/2f),(int)Math.Ceiling(box.Left),(int)Math.Floor(box.Right)-size);
            int y0=Math.Clamp((int)Math.Round(box.MidY-size/2f),(int)Math.Ceiling(box.Top),(int)Math.Floor(box.Bottom)-size);
            int Edge(int module)=>(int)Math.Round((double)module*size/matrix.Width);
            using var background=new SKPaint{Color=SKColors.White};canvas.DrawRect(box,background);
            using var ink=new SKPaint{Color=SKColors.Black,IsAntialias=false};
            for(int y=0;y<matrix.Height;y++)for(int x=0;x<matrix.Width;x++)if(matrix[x,y])
                canvas.DrawRect(x0+Edge(x),y0+Edge(y),Edge(x+1)-Edge(x),Edge(y+1)-Edge(y),ink);
            return;
        }
        int scale=(int)Math.Floor(box.Width/matrix.Width);
        if(scale<2)throw new InvalidDataException($"Код {binding.Symbology} ({binding.Field}) слишком плотный для выбранных размеров и dpi: требуется не меньше 2 точек на модуль.");
        int left=(int)Math.Round(box.MidX-matrix.Width*scale/2f);
        int top=(int)Math.Round(box.Top),h=(int)Math.Floor(box.Height);
        using var white=new SKPaint{Color=SKColors.White};canvas.DrawRect(box,white);
        using var black=new SKPaint{Color=SKColors.Black,IsAntialias=false};
        for(int y=0;y<matrix.Height;y++)for(int x=0;x<matrix.Width;x++)if(matrix[x,y]) {
            canvas.DrawRect(left+x*scale,top,scale,h,black);
        }
    }
    public static bool ValidEan13(string s) {
        if(s.Length!=13 || s.Any(c=>c is < '0' or > '9'))return false;
        return Ean13CheckDigit(s.AsSpan(0,12))==s[12];
    }
    public static string? TryCompleteEan13(string digits) {
        if(digits.Length!=12||digits.Any(c=>c is < '0' or > '9'))return null;
        return digits+Ean13CheckDigit(digits);
    }
    private static char Ean13CheckDigit(ReadOnlySpan<char> digits) {
        int sum=0;
        for(int i=0;i<digits.Length;i++)sum+=(digits[i]-'0')*(i%2==0?1:3);
        return (char)('0'+(10-sum%10)%10);
    }
    private static MonochromeRaster ToRaster(SKBitmap bitmap) {
        int stride=(bitmap.Width+7)/8;byte[] packed=new byte[stride*bitmap.Height];var pixels=bitmap.Pixels;
        for(int y=0;y<bitmap.Height;y++)for(int x=0;x<bitmap.Width;x++) {
            var c=pixels[y*bitmap.Width+x];
            if((c.Red*299+c.Green*587+c.Blue*114)<128000)packed[y*stride+x/8]|=(byte)(0x80>>(x%8));
        }
        return new(bitmap.Width,bitmap.Height,packed);
    }
    private static MonochromeRaster Rotate(MonochromeRaster r,int angle) {
        if(angle==0)return r;
        int width=angle is 90 or 270?r.Height:r.Width,height=angle is 90 or 270?r.Width:r.Height;
        int stride=(width+7)/8;var result=new MonochromeRaster(width,height,new byte[stride*height]);
        for(int y=0;y<r.Height;y++)for(int x=0;x<r.Width;x++)if(r.Black(x,y)) {
            var (xx,yy)=angle switch{90=>(r.Height-1-y,x),180=>(r.Width-1-x,r.Height-1-y),_=>(y,r.Width-1-x)};
            result.Data[yy*stride+xx/8]|=(byte)(0x80>>(xx%8));
        }
        return result;
    }
    private static byte[] ToPng(MonochromeRaster r) {
        using var bitmap=new SKBitmap(r.Width,r.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);var pixels=new SKColor[r.Width*r.Height];
        for(int y=0;y<r.Height;y++)for(int x=0;x<r.Width;x++)pixels[y*r.Width+x]=r.Black(x,y)?SKColors.Black:SKColors.White;
        bitmap.Pixels=pixels;using var image=SKImage.FromBitmap(bitmap);using var data=image.Encode(SKEncodedImageFormat.Png,100);
        return data.ToArray();
    }
}


