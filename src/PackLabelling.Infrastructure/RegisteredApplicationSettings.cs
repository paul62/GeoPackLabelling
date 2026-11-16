using System.Text.Json;
using PackLabelling.Core;
using PackLabelling.Contracts;

namespace PackLabelling.Infrastructure;

public sealed class RegisteredApplicationSettings {
    public int Version {get;set;}=1;
    public long Revision {get;set;}
    public EquipmentOptions Application {get;set;}=new();
    public SqlConnectionParameters LocalDatabase {get;set;}=new(){Server=@".\PACKLABELLING",Database="PackLabelling",Login="packlabelling_service",AdditionalParameters="Encrypt=True;TrustServerCertificate=True;Connect Timeout=5"};
    public SqlConnectionParameters RemoteDatabase {get;set;}=new();
    public bool UseSavedDeviceAddresses {get;set;}=true;
    public void Validate() {
        if(Version!=1)throw new InvalidDataException("Неизвестная версия настроек в реестре.");
        Application.Simulation=false;
        Application.LocalSqlConnectionString=LocalDatabase.Build();Application.ConnectionString=RemoteDatabase.Build(allowEmpty:true);
        Application.Validate(allowUnconfiguredDevices:true);
        ValidateProfiles();
    }
    public void ValidateProfiles() {
        MxlDataProfiles.Validate(Application);
        var profiles=new Dictionary<string,PackLabelling.Labels.LabelProfile>(StringComparer.Ordinal);
        foreach(var pair in Application.MxlProfiles) {
            var profile=JsonSerializer.Deserialize<PackLabelling.Labels.LabelProfile>(pair.Value,WireJson.Options)??throw new InvalidDataException("Пустой профиль MXL: "+pair.Key);
            profile.Validate();profiles[pair.Key]=profile;
        }
        void RequireProfile(string name,MarkerOptions marker) {
            if(!profiles.TryGetValue(name,out var profile))throw new InvalidDataException("Добавьте профиль MXL в настройках: "+name);
            if(marker.Transport=="WindowsDriver") {
                if(profile.Language!="WindowsDriver"||profile.Dpi!=marker.WindowsDpi)throw new InvalidDataException("Для "+marker.Id+" язык профиля должен быть WindowsDriver, а DPI профиля и принтера должны совпадать.");
            } else if(profile.Language=="WindowsDriver")throw new InvalidDataException("Профиль WindowsDriver нельзя использовать для TCP/FTP: "+marker.Id);
        }
        foreach(var marker in Application.Markers) {
            if(Path.GetExtension(marker.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))RequireProfile(marker.MxlProfileFile,marker);
            foreach(var mapped in Application.ErpArticles.Templates.Values)RequireProfile(marker.Id==MarkerId.Roll?mapped.RollProfile:mapped.PalletProfile,marker);
        }
    }
    public static RegisteredApplicationSettings From(EquipmentOptions options) {
        var result=new RegisteredApplicationSettings{Application=options,RemoteDatabase=SqlConnectionParameters.From(options.ConnectionString)};
        if(!string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))result.LocalDatabase=SqlConnectionParameters.From(options.LocalSqlConnectionString);
        return result;
    }
    public RegisteredApplicationSettings Copy()=>JsonSerializer.Deserialize<RegisteredApplicationSettings>(JsonSerializer.Serialize(this,WireJson.Options),WireJson.Options)??throw new InvalidDataException("Пустые настройки.");
}
