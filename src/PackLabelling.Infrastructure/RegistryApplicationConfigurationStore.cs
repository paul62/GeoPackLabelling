using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Core;
using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

[SupportedOSPlatform("windows")]
public sealed class RegistryApplicationConfigurationStore(WindowsRegistrySettings store):IApplicationConfigurationStore {
    public async Task SaveAsync(string configuration,long expectedRevision,CancellationToken ct) {
        if(configuration.Length>786432)throw new InvalidDataException("Настройки слишком велики.");
        var value=JsonSerializer.Deserialize<RegisteredApplicationSettings>(configuration,WireJson.Options)??throw new InvalidDataException("Пустые настройки.");
        value.Validate();
        if(!string.IsNullOrWhiteSpace(value.Application.OperatorGroup))_ = (System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(value.Application.OperatorGroup).Translate(typeof(System.Security.Principal.SecurityIdentifier));
        foreach(string json in value.Application.MxlProfiles.Values) {
            if(System.Text.Encoding.UTF8.GetByteCount(json)>65536)throw new InvalidDataException("Профиль MXL слишком велик.");
            (JsonSerializer.Deserialize<LabelProfile>(json,WireJson.Options)??throw new InvalidDataException("Пустой профиль MXL.")).Validate();
        }
        string station=await ReadStationAsync(value.LocalDatabase.Build(),ct);
        if(station!=value.Application.StationId)throw new InvalidDataException("StationId не совпадает с существующей локальной базой. Перепривязка базы запрещена.");
        value.UseSavedDeviceAddresses=false;store.Save(value,expectedRevision);
    }
    public static async Task<string> ReadStationAsync(string connection,CancellationToken ct) {
        var builder=new SqlConnectionStringBuilder(connection){Pooling=false};
        await using var c=new SqlConnection(builder.ConnectionString);await c.OpenAsync(ct);
        using var q=c.CreateCommand();q.CommandTimeout=5;
        q.CommandText="SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1";
        string station=Convert.ToString(await q.ExecuteScalarAsync(ct))??"";
        if(!System.Text.RegularExpressions.Regex.IsMatch(station,"^[a-z0-9_.-]{1,64}$"))throw new InvalidDataException("В локальной базе нет корректного StationId.");
        return station;
    }
}
