using System.Text.RegularExpressions;

namespace PackLabelling.Labels;

public sealed class LabelProfile {
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowDataBindingOverrides {get;set;}
    public double WidthMm {get;set;}=100;
    public double HeightMm {get;set;}=75;
    public double MarginMm {get;set;}=2;
    public int Dpi {get;set;}
    public int PictureDpi {get;set;}=120;
    public string QrErrorCorrection {get;set;}="M";
    public string QrErrorCorrectionField {get;set;}="";
    public int QrQuietZoneModules {get;set;}=4;
    public string Language {get;set;}="";
    public int Rotation {get;set;}
    public bool AllowFontSubstitution {get;set;}
    public float MinimumFontPoints {get;set;}=5;
    public Dictionary<string,string> JobBindings {get;set;}=[];
    public Dictionary<string,string> ComputedFields {get;set;}=[];
    public Dictionary<string,BarcodeBinding> Barcodes {get;set;}=[];
    public Dictionary<string,string> NamedTextFields {get;set;}=[];

    public void Validate() {
        SubstitutionFields.Validate(ComputedFields);
        if(!double.IsFinite(WidthMm) || !double.IsFinite(HeightMm) || !double.IsFinite(MarginMm) ||
            WidthMm is < 10 or > 500 || HeightMm is < 10 or > 500 || MarginMm<1 || MarginMm*2>=Math.Min(WidthMm,HeightMm))
            throw new InvalidDataException("Задайте размеры макета 10..500 мм и поля не меньше 1 мм.");
        if(Dpi is not (203 or 300 or 406))throw new InvalidDataException("Укажите фактическое разрешение PM43: 203, 300 или 406 dpi.");
        if(PictureDpi is <72 or >1200)throw new InvalidDataException("Разрешение исходных рисунков MXL должно быть 72..1200 DPI.");
        if(QrErrorCorrection is not ("L" or "M" or "Q" or "H"))throw new InvalidDataException("Выберите защиту QR от повреждений: L, M, Q или H.");
        if(QrQuietZoneModules is <0 or >16)throw new InvalidDataException("Отступ QR должен быть от 0 до 16 модулей.");
        if(QrErrorCorrectionField.Length>128||QrErrorCorrectionField.Any(char.IsControl))throw new InvalidDataException("Укажите имя поля ERP для защиты QR до 128 символов.");
        if(Language is not ("Fingerprint" or "ZSim" or "WindowsDriver"))throw new InvalidDataException("Выберите язык: Fingerprint, ZSim или WindowsDriver.");
        if(Rotation is not (0 or 90 or 180 or 270))throw new InvalidDataException("Поворот должен быть 0, 90, 180 или 270.");
        double physicalWidth=Rotation is 90 or 270?HeightMm:WidthMm;
        if(Language!="WindowsDriver" && physicalWidth>104)throw new InvalidDataException("Ширина поперёк головки PM43 не должна превышать 104 мм. Для макета 150×100 задайте поворот 90°.");
        if(!float.IsFinite(MinimumFontPoints) || MinimumFontPoints is < 4 or > 12)
            throw new InvalidDataException("Минимальный кегль должен быть 4..12 pt.");
        if((long)Math.Round(WidthMm*Dpi/25.4)*Math.Round(HeightMm*Dpi/25.4)>8000000)
            throw new InvalidDataException("Растр превышает 8 миллионов точек.");
        if(JobBindings.Count>64 || Barcodes.Count>32 || NamedTextFields.Count>32)
            throw new InvalidDataException("Слишком много привязок макета.");
        foreach(var b in Barcodes.Values)if(b.Rotation is not (0 or 90 or 180 or 270) || b.Symbology is not ("Qr" or "Ean13" or "Code128") || string.IsNullOrWhiteSpace(b.Field))
            throw new InvalidDataException("Привязка кода должна содержать Qr / Ean13 / Code128 и имя поля.");
    }

    public IReadOnlyList<string> RequiredFields(MxlDocument document) {
        var fields=new HashSet<string>(StringComparer.Ordinal);
        foreach(var cell in document.Rows.SelectMany(r=>r.Cells)) {
            if(NamedTextFields.Any(n=>document.NamedItems.Any(i=>i.Name==n.Key && i.Range?.Contains(cell.Row,cell.Column)==true)))continue;
            switch(document.CellValue(cell,15)) {
                case 1: if(!string.IsNullOrWhiteSpace(cell.Text))fields.Add(cell.Text);break;
                case 2: foreach(Match m in Regex.Matches(cell.Text,@"\[([^\[\]]+)\]"))fields.Add(m.Groups[1].Value);break;
            }
        }
        foreach(var b in Barcodes.Values)fields.Add(b.Field);
        foreach(string field in NamedTextFields.Values)fields.Add(field);
        return fields.Order(StringComparer.Ordinal).ToArray();
    }

    public void ValidateNames(MxlDocument document) {
        foreach(var item in document.NamedItems.Where(n=>n.DrawingId is not null))
            if(!Barcodes.ContainsKey(item.Name))throw new InvalidDataException("Для именованного рисунка требуется явная привязка кода: "+item.Name);
        foreach(string name in Barcodes.Keys) {
            var item=document.NamedItems.SingleOrDefault(n=>n.Name==name && n.DrawingId is not null);
            if(item is null || !document.Drawings.Any(d=>d.Id==item.DrawingId))throw new InvalidDataException("В MXL нет именованного рисунка: "+name);
        }
        foreach(string name in NamedTextFields.Keys)
            if(!document.NamedItems.Any(n=>n.Name==name && n.Range is not null))throw new InvalidDataException("В MXL нет именованной области: "+name);
    }
}

public sealed class BarcodeBinding {
    public string Symbology {get;set;}="";
    public string Field {get;set;}="";
    public int Rotation {get;set;}
    public bool UseCellBounds {get;set;}
}
