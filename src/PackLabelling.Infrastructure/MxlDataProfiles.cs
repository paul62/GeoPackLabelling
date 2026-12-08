using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

public static class MxlDataProfiles {
    public static string TemplateKey(string file) {
        string key=file.Replace('\\','/');
        if(string.IsNullOrWhiteSpace(key)||key.StartsWith('/')||key.Contains(':')||key.Split('/').Any(p=>p is "" or "." or "..")||!Path.GetExtension(key).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Укажите относительный путь к макету MXL внутри папки Templates.");
        return key;
    }
    public static string? Assigned(EquipmentOptions options,string template) {
        string key=TemplateKey(template);
        var found=options.MxlTemplateProfiles.Where(p=>string.Equals(TemplateKey(p.Key),key,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(found.Length>1)throw new InvalidDataException("Повторное назначение профиля макету: "+template);
        return found.SingleOrDefault().Value;
    }
    public static int BlowAfterSensorMs(EquipmentOptions options,string template) {
        string key=TemplateKey(template);
        return options.MxlTemplateBlowAfterSensorMs.SingleOrDefault(p=>string.Equals(TemplateKey(p.Key),key,StringComparison.OrdinalIgnoreCase)).Value;
    }
    public static WindowsMediaFormat? WindowsMedia(EquipmentOptions options,string template) {
        string key=TemplateKey(template);
        var media=options.MxlTemplateWindowsMedia.SingleOrDefault(p=>string.Equals(TemplateKey(p.Key),key,StringComparison.OrdinalIgnoreCase)).Value;
        media?.Validate();
        return media;
    }
    public static LabelProfile Apply(EquipmentOptions options,string template,LabelProfile printing,MxlDocument document) {
        if(options.MxlDataProfiles.Count==0&&options.MxlTemplateProfiles.Count==0)return printing;
        string name=Assigned(options,template)??throw new InvalidDataException("Макету «"+template+"» не назначен профиль замены данных.");
        if(!options.MxlDataProfiles.TryGetValue(name,out var json))throw new InvalidDataException("Профиль замены данных не найден: "+name);
        var profile=MxlDataProfile.Read(json);profile.Validate();return profile.Apply(printing,document,allowOverrides:true);
    }
    public static void Validate(EquipmentOptions options) {
        if(options.MxlDataProfiles.Count>1000||options.MxlTemplateProfiles.Count>1000)throw new InvalidDataException("Слишком много профилей или назначений макетов.");
        foreach(var pair in options.MxlDataProfiles) {
            RequireName(pair.Key);if(System.Text.Encoding.UTF8.GetByteCount(pair.Value)>65536)throw new InvalidDataException("Профиль замены данных превышает 64 КБ.");
            MxlDataProfile.Read(pair.Value).Validate();
        }
        var mediaKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(options.MxlTemplateWindowsMedia.Count>1000)throw new InvalidDataException("Слишком много назначений форматов носителя.");
        foreach(var pair in options.MxlTemplateWindowsMedia) {
            if(!mediaKeys.Add(TemplateKey(pair.Key))||pair.Value is null)
                throw new InvalidDataException("Некорректное назначение формата макету: "+pair.Key);
            pair.Value.Validate();
        }
        var delays=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(options.MxlTemplateBlowAfterSensorMs.Count>1000)throw new InvalidDataException("Слишком много настроек поддува.");
        foreach(var pair in options.MxlTemplateBlowAfterSensorMs)
            if(!delays.Add(TemplateKey(pair.Key))||pair.Value is <0 or >10000)
                throw new InvalidDataException("Поддув: укажите 0–10 000 мс для "+pair.Key+".");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var pair in options.MxlTemplateProfiles) {
            if(!keys.Add(TemplateKey(pair.Key)))throw new InvalidDataException("Повторное назначение профиля макету: "+pair.Key);
            if(!options.MxlDataProfiles.ContainsKey(pair.Value))throw new InvalidDataException("Профиль замены данных не найден: "+pair.Value);
        }
    }
    public static void RequireName(string name) {
        if(string.IsNullOrWhiteSpace(name)||name.Length>128||name.Any(char.IsControl))throw new InvalidDataException("Укажите имя профиля до 128 символов.");
    }
}
