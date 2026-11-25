using System.Text.Json;

namespace PackLabelling.Labels;

// Reusable substitutions only. Paper size, DPI and printer language are kept in LabelProfile.
public sealed class MxlDataProfile {
    public string QrErrorCorrection {get;set;}="M";
    public string QrErrorCorrectionField {get;set;}="";
    public int QrQuietZoneModules {get;set;}=4;
    public Dictionary<string,string> JobBindings {get;set;}=[];
    public Dictionary<string,string> ComputedFields {get;set;}=[];
    public Dictionary<string,BarcodeBinding> Barcodes {get;set;}=[];
    public Dictionary<string,string> NamedTextFields {get;set;}=[];
    public static MxlDataProfile Read(string json)=>JsonSerializer.Deserialize<MxlDataProfile>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Пустой профиль замены данных.");
    public string Json()=>JsonSerializer.Serialize(this);
    public void Validate() {
        var profile=Apply(new(){Dpi=203,Language="WindowsDriver"});profile.Validate();
        foreach(var pair in JobBindings.Concat(NamedTextFields))
            if(string.IsNullOrWhiteSpace(pair.Key)||string.IsNullOrWhiteSpace(pair.Value)||pair.Key.Length>128||pair.Value.Length>128||pair.Key.Any(char.IsControl)||pair.Value.Any(char.IsControl))
                throw new InvalidDataException("Укажите имена параметров и полей данных до 128 символов.");
        foreach(var pair in Barcodes)if(string.IsNullOrWhiteSpace(pair.Key)||pair.Key.Length>128||pair.Key.Any(char.IsControl))throw new InvalidDataException("Укажите имя рисунка кода до 128 символов.");
    }
    public LabelProfile Apply(LabelProfile printing,MxlDocument? document=null,bool allowOverrides=false) {
        var result=JsonSerializer.Deserialize<LabelProfile>(JsonSerializer.Serialize(printing))!;
        var copy=Read(Json());
        result.JobBindings=copy.JobBindings;result.Barcodes=copy.Barcodes;result.NamedTextFields=copy.NamedTextFields;
        result.ComputedFields=copy.ComputedFields;
        result.QrErrorCorrection=copy.QrErrorCorrection;result.QrErrorCorrectionField=copy.QrErrorCorrectionField;
        result.QrQuietZoneModules=copy.QrQuietZoneModules;
        result.AllowDataBindingOverrides=printing.AllowDataBindingOverrides||allowOverrides;
        if(document is not null) {
            result.Barcodes=result.Barcodes.Where(p=>document.NamedItems.Any(n=>n.Name==p.Key&&n.DrawingId is not null)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
            result.NamedTextFields=result.NamedTextFields.Where(p=>document.NamedItems.Any(n=>n.Name==p.Key&&n.Range is not null)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
            var required=result.RequiredFields(document).ToHashSet(StringComparer.Ordinal);
            result.JobBindings=result.JobBindings.Where(p=>required.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
            result.ComputedFields=SubstitutionFields.UsedBy(result.ComputedFields,required.Concat(result.JobBindings.Values).Append(result.QrErrorCorrectionField));
        }
        return result;
    }
}
