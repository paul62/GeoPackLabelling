using System.Drawing;

namespace PackLabelling.Labels;

public static class PreviewPrintGeometry {
    // Windows page/printable rectangles are in hundredths of an inch.
    // White label margins may overlap hardware margins; printed content may not.
    public static void Validate(SizeF imageInches,RectangleF inkInches,RectangleF page,RectangleF printable) {
        const float tolerance=1; // driver paper sizes are rounded to 1/100 inch
        if(page.Width+tolerance<imageInches.Width*100||page.Height+tolerance<imageInches.Height*100)
            throw new InvalidOperationException($"Размер этикетки {imageInches.Width*25.4:0.##} × {imageInches.Height*25.4:0.##} мм, бумага драйвера {page.Width*0.254:0.##} × {page.Height*0.254:0.##} мм. Выберите размер бумаги и ориентацию в свойствах выбранного принтера.");
        if(inkInches.IsEmpty)return;
        var ink=new RectangleF(inkInches.X*100,inkInches.Y*100,inkInches.Width*100,inkInches.Height*100);
        if(ink.Left<printable.Left-tolerance||ink.Top<printable.Top-tolerance||ink.Right>printable.Right+tolerance||ink.Bottom>printable.Bottom+tolerance)
            throw new InvalidOperationException("Содержимое этикетки выходит за печатную область драйвера. Проверьте поля и ориентацию бумаги в свойствах выбранного принтера. Масштаб этикетки автоматически не меняется.");
    }
}
