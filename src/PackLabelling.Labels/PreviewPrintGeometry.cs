using System.Drawing;

namespace PackLabelling.Labels;

public static class PreviewPrintGeometry {
    public const double MediaTolerancePercent=5;
    public static bool MediaMatches(double imageWidth,double imageHeight,double paperWidth,double paperHeight) =>
        paperWidth>0&&paperHeight>0&&Math.Abs(imageWidth-paperWidth)<=paperWidth*MediaTolerancePercent/100&&
        Math.Abs(imageHeight-paperHeight)<=paperHeight*MediaTolerancePercent/100;
    public static string? Clipping(RectangleF ink,RectangleF printable,double scaleToMm,double tolerance=0) {
        if(ink.IsEmpty)return null;
        foreach(var (edge,distance) in new[]{("слева",printable.Left-ink.Left),("справа",ink.Right-printable.Right),
            ("сверху",printable.Top-ink.Top),("снизу",ink.Bottom-printable.Bottom)})
            if(distance>tolerance)return $"Содержимое выходит за область печати драйвера {edge} на {distance*scaleToMm:0.##} мм.";
        return null;
    }
    // Windows page/printable rectangles are in hundredths of an inch.
    // White label margins may overlap hardware margins; printed content may not.
    public static void Validate(SizeF imageInches,RectangleF inkInches,RectangleF page,RectangleF printable) {
        const float tolerance=1; // driver paper sizes are rounded to 1/100 inch
        if(!MediaMatches(imageInches.Width*100,imageInches.Height*100,page.Width,page.Height))
            throw new InvalidOperationException($"Размер этикетки {imageInches.Width*25.4:0.##} × {imageInches.Height*25.4:0.##} мм, бумага драйвера {page.Width*0.254:0.##} × {page.Height*0.254:0.##} мм. Выберите размер бумаги и ориентацию в свойствах выбранного принтера.");
        if(inkInches.IsEmpty)return;
        var ink=new RectangleF(inkInches.X*100,inkInches.Y*100,inkInches.Width*100,inkInches.Height*100);
        if(Clipping(ink,printable,0.254,tolerance) is {} clipping)throw new InvalidOperationException(clipping);
    }
}
