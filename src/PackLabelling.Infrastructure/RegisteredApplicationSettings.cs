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
        _=ErpArticleSource.QuoteTable(Application.PrintedRollsTable,"Таблица напечатанных рулонов");
        ValidateProfiles();
    }
    public void ValidateProfiles() {
        MxlDataProfiles.Validate(Application);
        foreach(var pair in Application.MxlProfiles) {
            var profile=JsonSerializer.Deserialize<PackLabelling.Labels.LabelProfile>(pair.Value,WireJson.Options)??throw new InvalidDataException("Пустой профиль MXL: "+pair.Key);
            profile.Validate();
        }
    }
    public static RegisteredApplicationSettings From(EquipmentOptions options) {
        var result=new RegisteredApplicationSettings{Application=options,RemoteDatabase=SqlConnectionParameters.From(options.ConnectionString)};
        if(!string.IsNullOrWhiteSpace(options.LocalSqlConnectionString))result.LocalDatabase=SqlConnectionParameters.From(options.LocalSqlConnectionString);
        return result;
    }
    public RegisteredApplicationSettings ReadOnlyView() {
        var view=Copy();
        view.Application.ConnectionString="";
        view.Application.LocalSqlConnectionString="";
        foreach(var endpoint in new[]{view.LocalDatabase,view.RemoteDatabase}) {
            endpoint.Password="";
            endpoint.AdditionalParameters="";
        }
        foreach(var plc in view.Application.Plcs)
            if(Uri.TryCreate(plc.EndpointUrl,UriKind.Absolute,out var address)&&address.UserInfo.Length>0)
                plc.EndpointUrl=new UriBuilder(address){UserName="",Password=""}.Uri.ToString();
        return view;
    }
    public RegisteredApplicationSettings Copy()=>JsonSerializer.Deserialize<RegisteredApplicationSettings>(JsonSerializer.Serialize(this,WireJson.Options),WireJson.Options)??throw new InvalidDataException("Пустые настройки.");
}
