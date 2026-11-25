using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

// Detached administrator draft; applying it does not write files or live settings.
public sealed class MxlDataProfileCatalog {
    private readonly EquipmentOptions _options;
    public MxlDataProfileCatalog(EquipmentOptions options) {
        _options=JsonSerializer.Deserialize<EquipmentOptions>(JsonSerializer.Serialize(options))!;
        if(_options.MxlDataProfiles.Count==0&&_options.MxlTemplateProfiles.Count==0)ImportLegacy();
        MxlDataProfiles.Validate(_options);
    }
    public string[] Names=>_options.MxlDataProfiles.Keys.Order(StringComparer.Ordinal).ToArray();
    public string Read(string name)=>_options.MxlDataProfiles.TryGetValue(name,out var json)?json:throw new InvalidDataException("Профиль не найден: "+name);
    public string? Assigned(string template)=>MxlDataProfiles.Assigned(_options,template);
    public int BlowAfterSensorMs(string template)=>MxlDataProfiles.BlowAfterSensorMs(_options,template);
    public void SetBlowAfterSensorMs(string template,int duration) {
        if(duration is <0 or >10000)throw new InvalidDataException("Поддув: укажите 0–10 000 мс.");
        string key=MxlDataProfiles.TemplateKey(template);
        var saved=_options.MxlTemplateBlowAfterSensorMs;
        foreach(string old in saved.Keys.Where(k=>string.Equals(MxlDataProfiles.TemplateKey(k),key,StringComparison.OrdinalIgnoreCase)).ToArray())saved.Remove(old);
        if(duration>0)saved[key]=duration;
    }
    public string[] Templates(string name)=>_options.MxlTemplateProfiles.Where(p=>p.Value==name).Select(p=>p.Key).Order(StringComparer.Ordinal).ToArray();
    public void Save(string name,string json) {
        MxlDataProfiles.RequireName(name);var profile=MxlDataProfile.Read(json);profile.Validate();
        if(System.Text.Encoding.UTF8.GetByteCount(profile.Json())>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        _options.MxlDataProfiles[name]=profile.Json();
    }
    public void Create(string name,string? copyFrom=null) {
        if(_options.MxlDataProfiles.ContainsKey(name))throw new InvalidDataException("Профиль с таким именем уже существует.");
        Save(name,copyFrom is null?new MxlDataProfile().Json():Read(copyFrom));
    }
    public void Rename(string oldName,string name) {
        MxlDataProfiles.RequireName(name);
        if(name==oldName)return;
        if(_options.MxlDataProfiles.ContainsKey(name))throw new InvalidDataException("Профиль с таким именем уже существует.");
        string json=Read(oldName);_options.MxlDataProfiles[name]=json;
        foreach(string file in Templates(oldName))_options.MxlTemplateProfiles[file]=name;
        _options.MxlDataProfiles.Remove(oldName);
    }
    public void Delete(string name) {
        if(Templates(name).Length>0)throw new InvalidOperationException("Профиль используется макетами. Сначала назначьте им другой профиль.");
        _options.MxlDataProfiles.Remove(name);
    }
    public void Assign(string template,string name) {
        _=Read(name);string key=MxlDataProfiles.TemplateKey(template);
        foreach(string old in _options.MxlTemplateProfiles.Keys.Where(k=>string.Equals(MxlDataProfiles.TemplateKey(k),key,StringComparison.OrdinalIgnoreCase)).ToArray())_options.MxlTemplateProfiles.Remove(old);
        _options.MxlTemplateProfiles[key]=name;
    }
    public void Unassign(string template) {
        foreach(string key in _options.MxlTemplateProfiles.Keys.Where(k=>string.Equals(MxlDataProfiles.TemplateKey(k),MxlDataProfiles.TemplateKey(template),StringComparison.OrdinalIgnoreCase)).ToArray())_options.MxlTemplateProfiles.Remove(key);
    }
    public EquipmentOptions Build() {
        MxlDataProfiles.Validate(_options);
        return JsonSerializer.Deserialize<EquipmentOptions>(JsonSerializer.Serialize(_options))!;
    }
    private void ImportLegacy() {
        var sources=_options.Markers.Select(m=>(File:m.TemplateFile,Profile:m.MxlProfileFile))
            .Concat(_options.ErpArticles.Templates.Values.SelectMany(t=>new[]{(t.RollMxl,t.RollProfile),(t.PalletMxl,t.PalletProfile)}));
        foreach(var (file,printing) in sources) {
            if(!Path.GetExtension(file).Equals(".mxl",StringComparison.OrdinalIgnoreCase)||!_options.MxlProfiles.TryGetValue(printing,out var json))continue;
            var data=MxlDataProfile.Read(json);string signature=Signature(data);
            string? name=Names.FirstOrDefault(n=>Signature(MxlDataProfile.Read(Read(n)))==signature);
            if(name is null) {
                string basis=Path.GetFileNameWithoutExtension(printing.Replace('\\','/'));if(string.IsNullOrWhiteSpace(basis))basis="Профиль";
                name=basis;for(int i=2;_options.MxlDataProfiles.ContainsKey(name);i++)name=basis+" "+i;
                Save(name,data.Json());
            }
            string? previous=Assigned(file);
            if(previous is not null&&previous!=name)throw new InvalidDataException("Макету «"+file+"» назначены разные старые подстановки. Согласуйте их перед переносом.");
            Assign(file,name);
        }
    }
    private static string Signature(MxlDataProfile profile)=>JsonSerializer.Serialize(new {
        profile.QrErrorCorrection,profile.QrErrorCorrectionField,profile.QrQuietZoneModules,
        Job=profile.JobBindings.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray(),
        Computed=profile.ComputedFields.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray(),
        Text=profile.NamedTextFields.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray(),
        Codes=profile.Barcodes.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray()
    });
}
