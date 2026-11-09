using System.Security.Cryptography;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class OfflineQrOptions {
    public string QRAlphabet {get;set;}="0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public int QRUniqueLength {get;set;}=7;
    // Legacy value is accepted when reading old configuration; generation derives the length.
    public int QRLength=>QrRules.Length;
    public int QRRandomLength {get;set;}
    public void Validate(bool requireConfigured=false) {
        if(QRAlphabet.Length is <2 or >256 || QRAlphabet.Any(c=>char.IsSurrogate(c)||char.IsControl(c)||char.IsWhiteSpace(c)) || QRAlphabet.Distinct().Count()!=QRAlphabet.Length)
            throw new ArgumentException("Алфавит QR должен содержать от 2 до 256 различных символов без пробелов, управляющих символов и суррогатных пар.");
        if(QRUniqueLength is <1 or >64)
            throw new ArgumentException("Задайте QRUniqueLength от 1 до 64. Длина случайной части рассчитывается автоматически.");
    }
}

public static class OfflineQrCode {
    public static readonly DateTimeOffset Epoch=new(1992,11,11,0,0,0,TimeSpan.Zero);
    public static string Unique(DateTimeOffset utc,OfflineQrOptions options) {
        options.Validate();
        long ticks=checked(utc.UtcTicks-Epoch.UtcTicks);
        if(ticks<0)throw new InvalidDataException("Время ПК раньше начала отсчёта QR: 11.11.1992 UTC.");
        long value=ticks/TimeSpan.TicksPerMillisecond;
        var result=new char[options.QRUniqueLength];Array.Fill(result,options.QRAlphabet[0]);
        for(int i=result.Length-1;i>=0&&value>0;i--){result[i]=options.QRAlphabet[(int)(value%options.QRAlphabet.Length)];value/=options.QRAlphabet.Length;}
        if(value!=0)throw new InvalidDataException("QRUniqueLength недостаточно для текущего времени; код не обрезается.");
        return new string(result);
    }
    public static int RandomLength(string? site,string? manufacturer,OfflineQrOptions options) {
        if(string.IsNullOrWhiteSpace(site)||string.IsNullOrWhiteSpace(manufacturer))throw new InvalidDataException("Для расчёта случайной части QR нужны QRSiteAddress и QRManufacturer артикула.");
        int length=QrRules.Length-site.Length-manufacturer.Length-options.QRUniqueLength;
        if(length<1)throw new InvalidDataException("Префикс и код времени не оставляют места для случайной части QR длиной 27 символов.");
        return length;
    }
    public static string Generate(string? site,string? manufacturer,DateTimeOffset utc,OfflineQrOptions options) {
        options.Validate(requireConfigured:true);
        if(string.IsNullOrWhiteSpace(site)||string.IsNullOrWhiteSpace(manufacturer))throw new InvalidDataException("Для автономного QR заполните QRSiteAddress и QRManufacturer (код завода и линии).");
        string unique=Unique(utc,options);
        var random=new char[RandomLength(site,manufacturer,options)];
        for(int i=0;i<random.Length;i++)random[i]=options.QRAlphabet[RandomNumberGenerator.GetInt32(options.QRAlphabet.Length)];
        return site+manufacturer+unique+new string(random);
    }
}
