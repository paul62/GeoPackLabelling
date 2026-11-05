using System.Net;
using System.Net.Sockets;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record StoredEquipmentSettings(long Revision,EquipmentConnectionSettings Values,DateTimeOffset UpdatedUtc);
public interface IEquipmentSettingsStore {
    Task<StoredEquipmentSettings?> ReadEquipmentSettingsAsync(CancellationToken ct);
    Task<StoredEquipmentSettings> SaveEquipmentSettingsAsync(EquipmentConnectionSettings values,long expectedRevision,CancellationToken ct);
}
public sealed class EquipmentSettingsSchemaException() : IOException("Обновите схему локальной БД скриптом Setup-Local-Database.cmd: таблица настроек оборудования отсутствует.");
public sealed class EquipmentSettingsConflictException() : InvalidOperationException("Настройки уже изменены в другом окне. Нажмите «Обновить» и повторите изменения.");

public static class EquipmentConnections {
    public static EquipmentConnectionSettings Current(EquipmentOptions options)=>new(options.LineNumber,
        options.Plcs.Select(p=>new DeviceAddress(NetworkDeviceKind.Plc,p.Id,
            Uri.TryCreate(p.EndpointUrl,UriKind.Absolute,out var u)?u.Host.Trim('[',']'):"",
            Uri.TryCreate(p.EndpointUrl,UriKind.Absolute,out var endpoint)&&endpoint.Port>0?endpoint.Port:p.Protocol=="S7"?102:4840))
        .Concat(options.Markers.Select(m=>m.Transport=="WindowsDriver"?
            new DeviceAddress(NetworkDeviceKind.WindowsPrinter,m.Id.ToString(),m.WindowsPrinterName,0):
            new DeviceAddress(NetworkDeviceKind.Printer,m.Id.ToString(),m.Host,m.Port)))
        .OrderBy(d=>d.Kind).ThenBy(d=>d.Id,StringComparer.Ordinal).ToArray());
    public static EquipmentConnectionSettings Normalize(EquipmentOptions options,EquipmentConnectionSettings values) {
        if(values.LineNumber is <1 or >999999)throw new ArgumentException("Укажите номер линии от 1 до 999999.");
        var known=Current(options).Devices.Select(d=>(d.Kind,d.Id)).ToHashSet();
        if(values.Devices is null || values.Devices.Length!=known.Count || values.Devices.Any(d=>d is null) ||
            values.Devices.Select(d=>(d.Kind,d.Id)).Distinct().Count()!=known.Count || values.Devices.Any(d=>!known.Contains((d.Kind,d.Id))))
            throw new ArgumentException("Нужно указать все настроенные ПЛК и принтеры ровно по одному разу. Список устройств изменился — обновите окно.");
        var devices=values.Devices.Select(d=>d.Kind==NetworkDeviceKind.WindowsPrinter?
            d with{IpAddress=RequireQueueName(d.IpAddress),Port=0}:
            d with{IpAddress=RequireIp(d.IpAddress),Port=d.Port is >=1 and <=65535?d.Port:throw new ArgumentException("Порт должен быть от 1 до 65535.")})
            .OrderBy(d=>d.Kind).ThenBy(d=>d.Id,StringComparer.Ordinal).ToArray();
        if(!options.Simulation && (devices.Where(d=>d.Kind==NetworkDeviceKind.Plc).GroupBy(d=>d.IpAddress,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1) ||
            devices.Where(d=>d.Kind==NetworkDeviceKind.Printer).GroupBy(d=>d.IpAddress,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1) ||
            devices.Where(d=>d.Kind==NetworkDeviceKind.WindowsPrinter).GroupBy(d=>d.IpAddress,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1)))
            throw new ArgumentException("Один физический ПЛК или принтер должен обслуживаться одним обработчиком. Адреса устройств повторяются.");
        return new(values.LineNumber,devices);
    }
    private static string RequireQueueName(string? value) {
        value=value?.Trim()??"";
        if(value.Length is <1 or >256 || value.Contains("REPLACE",StringComparison.OrdinalIgnoreCase) ||
            value.Any(char.IsControl))throw new ArgumentException("Укажите установленное имя очереди принтера Windows.");
        return value;
    }
    private static string RequireIp(string value) {
        value=value?.Trim()??"";
        if(!IPAddress.TryParse(value,out var ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) || ip.IsIPv6Multicast)
            throw new ArgumentException("Укажите числовой IP-адрес устройства без протокола, порта и имени сервера: "+value);
        if(ip.AddressFamily==AddressFamily.InterNetwork && (ip.ToString()!=value || ip.GetAddressBytes()[0]>=224 || ip.GetAddressBytes()[0]==0))
            throw new ArgumentException("Некорректный IPv4-адрес: "+value);
        return ip.ToString();
    }
    public static void Apply(EquipmentOptions options,EquipmentConnectionSettings saved) {
        var devices=saved.Devices.Select(d=>{
            var marker=options.Markers.FirstOrDefault(m=>m.Id.ToString()==d.Id);
            if(marker?.Transport=="WindowsDriver"&&d.Kind==NetworkDeviceKind.Printer)
                return new DeviceAddress(NetworkDeviceKind.WindowsPrinter,d.Id,marker.WindowsPrinterName,0);
            return d;
        }).ToArray();
        var normalized=Normalize(options,saved with{Devices=devices});
        var urls=options.Plcs.ToDictionary(p=>p.Id,p=> {
            var device=normalized.Devices.Single(d=>d.Kind==NetworkDeviceKind.Plc&&d.Id==p.Id);
            var scheme=p.Protocol=="S7"?"s7":"opc.tcp";
            var uri=new UriBuilder(string.IsNullOrWhiteSpace(p.EndpointUrl)?scheme+"://127.0.0.1:"+(p.Protocol=="S7"?102:4840):p.EndpointUrl){Host=device.IpAddress,Port=device.Port};
            if(!uri.Scheme.Equals(scheme,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Протокол адреса ПЛК не совпадает с настройкой Protocol.");
            return uri.Uri.AbsoluteUri;
        });
        // Validate every value before changing any live option. Called only during service startup.
        foreach(var p in options.Plcs)p.EndpointUrl=urls[p.Id];
        foreach(var m in options.Markers) {
            var kind=m.Transport=="WindowsDriver"?NetworkDeviceKind.WindowsPrinter:NetworkDeviceKind.Printer;
            var device=normalized.Devices.Single(d=>d.Kind==kind&&d.Id==m.Id.ToString());
            if(kind==NetworkDeviceKind.WindowsPrinter)m.WindowsPrinterName=device.IpAddress;
            else {m.Host=device.IpAddress;m.Port=device.Port;}
        }
        options.LineNumber=normalized.LineNumber;
    }
}

public sealed class EquipmentSettingsManager(IEquipmentSettingsStore? store,EquipmentOptions options,RuntimeState state) {
    public async Task<EquipmentSettingsView> ReadAsync(CancellationToken ct) {
        StoredEquipmentSettings? saved=null;string? error=null;
        if(store is null)error="Настройте подключение к локальной SQL Server Express. Сохранение настроек без БД недоступно.";
        else try{saved=await store.ReadEquipmentSettingsAsync(ct);}catch(EquipmentSettingsSchemaException ex){error=ex.Message;}
        var snapshot=state.Snapshot();
        bool canSave=error is null && !snapshot.Running && !state.AnyBusy && !snapshot.Markers.Any(m=>m.CanApply) && snapshot.Configuration?.Changing!=true;
        return new(saved?.Revision??0,saved?.Values??EquipmentConnections.Current(options),options.LineNumber,
            snapshot.Configuration?.RestartRequired==true,canSave,error??snapshot.Configuration?.Error??(snapshot.Configuration?.RestartRequired==true?"Сохранено в локальной БД. Перезапустите службу оборудования для применения адресов.":canSave?null:"Для изменения настроек завершите задания и включите паузу."),saved?.UpdatedUtc);
    }
    public async Task<EquipmentSettingsView> SaveAsync(EquipmentConnectionSettings values,long expectedRevision,CancellationToken ct) {
        if(store is null)throw new InvalidOperationException("Подключение к локальной SQL Server Express не настроено.");
        if(expectedRevision<0)throw new ArgumentException("Неверная версия настроек.");
        var normalized=EquipmentConnections.Normalize(options,values);
        using var lease=state.BeginConfigurationChange();
        StoredEquipmentSettings saved;
        try {saved=await store.SaveEquipmentSettingsAsync(normalized,expectedRevision,ct);}
        catch(Exception ex) when(ex is not EquipmentSettingsConflictException and not EquipmentSettingsSchemaException and not ArgumentException) {
            // A failed commit acknowledgement can still mean the transaction was committed.
            state.ConfigurationSaved(uncertain:true);
            state.Log("Настройки","Сохранение адресов не подтверждено. Перезапустите службу для перечитывания локальной БД.","Проверить БД");
            throw;
        }
        state.ConfigurationSaved();
        state.Log("Настройки","Номер линии и адреса устройств сохранены в локальной БД. Требуется перезапуск службы.","Перезапуск");
        // Read only after releasing the write lease so the editor can remain usable.
        lease.Dispose();return new(saved.Revision,saved.Values,options.LineNumber,true,true,
            "Сохранено в локальной БД. Перезапустите службу оборудования для применения адресов.",saved.UpdatedUtc);
    }
}
