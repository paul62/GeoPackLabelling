using System.Globalization;
using System.Text.RegularExpressions;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class LogisticsValueSource {
    public string SourceMode {get;set;}="Field";
    public string SourceField {get;set;}="";
    public string ConstantValue {get;set;}="";
    internal string Read(IReadOnlyDictionary<string,string> values,string caption) {
        string? value=SourceMode=="Constant"?ConstantValue:values.GetValueOrDefault(SourceField);
        if(string.IsNullOrWhiteSpace(value))throw new InvalidDataException("Логистический код: не заполнено «"+caption+"»"+(SourceMode=="Field"?" (поле «"+SourceField+"»)":"")+".");
        return value.Trim();
    }
    internal void Validate(bool required,string caption) {
        if(SourceMode is not ("Field" or "Constant"))throw new ArgumentException("Выберите источник логистического кода: Field или Constant.");
        if(SourceField is null||ConstantValue is null||SourceField.Length>128||ConstantValue.Length>128||SourceField.Any(char.IsControl)||ConstantValue.Any(char.IsControl))throw new ArgumentException("Некорректный источник сегмента: "+caption);
        if(required&&string.IsNullOrWhiteSpace(SourceMode=="Field"?SourceField:ConstantValue))throw new ArgumentException("Настройте источник сегмента «"+caption+"».");
    }
}

public sealed class LogisticsCodeOptions {
    public bool Enabled {get;set;}
    public int CodeLength=>LogisticsRules.Length;
    public string DateFormat=>"yyMMdd";
    public string QuantityRule=>"Truncate";
    public LogisticsValueSource PlantCode {get;set;}=new(){SourceField="КодЗавода"};
    public LogisticsValueSource ProductionDate {get;set;}=new(){SourceField="BatchDate"};
    public LogisticsValueSource BatchNumber {get;set;}=new(){SourceField="BatchNumber"};
    public LogisticsValueSource BatchOrdinal {get;set;}=new(){SourceField="UnitNumber"};
    public LogisticsValueSource Gcp {get;set;}=new(){SourceField="ИдентификаторGCP"};
    public LogisticsValueSource ExpiryDate {get;set;}=new(){SourceField="ДатаОкончанияХранения"};
    public LogisticsValueSource Quantity {get;set;}=new(){SourceField="Количество"};
    public LogisticsValueSource UnitCode {get;set;}=new(){SourceField="ЕдиницаИзмерения"};
    public LogisticsValueSource ProductCode {get;set;}=new(){SourceField="КодТовара"};
    public string CaptionPattern {get;set;}="{PlantCode} {ProductionDate} {BatchNumber} {BatchOrdinal} {Gcp} {ExpiryDate} {Quantity} {UnitCode} {ProductCode}";
    internal (string Name,string Caption,int Width,LogisticsValueSource Source)[] Segments()=>[
        ("PlantCode","Код завода",3,PlantCode),("ProductionDate","Дата производства",6,ProductionDate),
        ("BatchNumber","Номер партии",5,BatchNumber),("BatchOrdinal","Номер в партии",3,BatchOrdinal),
        ("Gcp","Идентификатор GCP",9,Gcp),("ExpiryDate","Дата окончания хранения",6,ExpiryDate),
        ("Quantity","Количество",7,Quantity),("UnitCode","Единица измерения",3,UnitCode),("ProductCode","Код товара",6,ProductCode)];
    public void Validate() {
        foreach(var s in Segments()) {
            if(s.Source is null)throw new ArgumentException("Не задан источник сегмента «"+s.Caption+"».");
            s.Source.Validate(Enabled,s.Caption);
        }
        if(Enabled&&BatchOrdinal.SourceMode=="Constant")throw new ArgumentException("Номер в партии должен поступать из поля, а не быть постоянным значением.");
        if(CaptionPattern is null||CaptionPattern.Length is <1 or >512||CaptionPattern.Any(char.IsControl))throw new ArgumentException("Укажите формат подписи логистического кода длиной до 512 символов.");
        var names=Segments().Select(s=>s.Name).ToHashSet(StringComparer.Ordinal);
        string literals=Regex.Replace(CaptionPattern,@"\{([A-Za-z]+)\}",m=>names.Contains(m.Groups[1].Value)?"":throw new ArgumentException("Неизвестный сегмент подписи: "+m.Value));
        if(literals.Contains('{')||literals.Contains('}'))throw new ArgumentException("Неверные скобки в формате подписи логистического кода.");
    }
}

public sealed record LogisticsCodeResult(string Code,string Caption);
public static class LogisticsCode {
    public const string PayloadField=LogisticsRules.PayloadField;
    public const string CaptionField=LogisticsRules.CaptionField;
    public const string LegacyField="ТекстКода";
    public static LogisticsCodeResult Generate(LogisticsCodeOptions options,IReadOnlyDictionary<string,string> values) {
        options.Validate();var segments=new Dictionary<string,string>(StringComparer.Ordinal);
        DateOnly? production=null,expiry=null;
        foreach(var part in options.Segments()) {
            string raw=part.Source.Read(values,part.Caption),value;
            if(part.Name is "ProductionDate" or "ExpiryDate") {
                var date=Date(raw,part.Caption);value=date.ToString("yyMMdd",CultureInfo.InvariantCulture);
                if(part.Name=="ProductionDate")production=date;else expiry=date;
            } else if(part.Name=="Quantity") {
                if(!Regex.IsMatch(raw,@"\A[0-9]+(?:[.,][0-9]+)?\z")||!decimal.TryParse(raw.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount))
                    throw new InvalidDataException("Логистический код: количество должно быть неотрицательным числом без разделителей тысяч.");
                value=decimal.Truncate(amount).ToString("0",CultureInfo.InvariantCulture);
            } else {
                if(raw.Any(c=>c is <'0' or >'9'))throw new InvalidDataException("Логистический код: «"+part.Caption+"» должен содержать только цифры 0–9.");
                // PLC UnitNumber is commonly formatted as D6; its numeric ordinal still fits D3.
                value=part.Name is "BatchOrdinal" or "BatchNumber"?raw.TrimStart('0'):raw;
                if(value.Length==0)value="0";
            }
            if(value.Length>part.Width)throw new InvalidDataException($"Логистический код: «{part.Caption}» превышает {part.Width} символов; обрезание запрещено.");
            segments.Add(part.Name,value.PadLeft(part.Width,'0'));
        }
        if(expiry<production)throw new InvalidDataException("Логистический код: дата окончания хранения раньше даты производства.");
        string code=string.Concat(options.Segments().Select(s=>segments[s.Name]));
        LogisticsRules.Validate(code);
        string caption=Regex.Replace(options.CaptionPattern,@"\{([A-Za-z]+)\}",m=>segments[m.Groups[1].Value]);
        return new(code,caption);
    }
    private static DateOnly Date(string raw,string caption) {
        DateOnly date;
        if(raw.Length==6&&raw.All(c=>c is >= '0' and <= '9')) {
            try{date=new(2000+int.Parse(raw[..2],CultureInfo.InvariantCulture),int.Parse(raw[2..4],CultureInfo.InvariantCulture),int.Parse(raw[4..],CultureInfo.InvariantCulture));}
            catch(ArgumentOutOfRangeException){throw new InvalidDataException("Логистический код: неверная дата «"+caption+"».");}
        } else if(!DateOnly.TryParseExact(raw,["yyyy-MM-dd","dd.MM.yyyy"],CultureInfo.InvariantCulture,DateTimeStyles.None,out date))
            throw new InvalidDataException("Логистический код: для «"+caption+"» укажите дату ГГГГ-ММ-ДД, ДД.ММ.ГГГГ или ГГММДД.");
        if(date.Year is <2000 or >2099)throw new InvalidDataException("Логистический код: год должен быть в пределах 2000–2099.");
        return date;
    }
    public static UnitData Bind(UnitData unit,LogisticsCodeOptions options) {
        if(!options.Enabled||unit.Kind!=UnitKind.Pallet)return unit;
        var fields=(unit.LabelFields??System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal)).ToBuilder();
        // These keys describe the current PLC request, never a stale cached unit.
        var context=new Dictionary<string,string>(fields,StringComparer.Ordinal){["UnitNumber"]=unit.Number,["UNIT_NUMBER"]=unit.Number,
            ["BatchNumber"]=unit.Product.Batch,["BATCH"]=unit.Product.Batch,["BatchDate"]=unit.Product.BatchDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            ["ROLL_COUNT"]=unit.RollCount.ToString(CultureInfo.InvariantCulture)};
        var result=Generate(options,context);fields[PayloadField]=result.Code;fields[CaptionField]=result.Caption;fields[LegacyField]=result.Code;
        return unit with{LabelFields=fields.ToImmutable()};
    }
}
