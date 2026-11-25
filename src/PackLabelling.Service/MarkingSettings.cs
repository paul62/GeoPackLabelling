using Microsoft.Win32;
using System.Security.AccessControl;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

internal sealed class MarkingSettings(string station,string path,string? legacyPath=null) {
    public MarkingMode Load() {
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(WindowsRegistrySettings.MarkingKey(station));
        if(key?.GetValue("Mode") is {} value)
            return value is string json?Read(json):throw new InvalidDataException("Режим маркировки в реестре повреждён.");

        string? saved=File.Exists(path)?path:legacyPath;
        if(saved is null||!File.Exists(saved))return new();
        if(new FileInfo(saved).Length>4096)throw new InvalidDataException("Файл состояния маркировки слишком велик.");
        var mode=Read(File.ReadAllText(saved));
        Save(mode);
        return mode;
    }

    private static MarkingMode Read(string json) {
        if(json.Length>4096)throw new InvalidDataException("Запись режима маркировки слишком велика.");
        using var document=JsonDocument.Parse(json);
        var root=document.RootElement;
        return new(root.GetProperty("rollEnabled").GetBoolean(),root.GetProperty("palletEnabled").GetBoolean(),
            Optional("palletSide1Enabled"),Optional("palletSide2Enabled"));
        bool? Optional(string name)=>root.TryGetProperty(name,out var value)&&value.ValueKind!=JsonValueKind.Null?value.GetBoolean():null;
    }

    public void Save(MarkingMode mode) {
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        string path=WindowsRegistrySettings.MarkingKey(station);
        using var key=root.OpenSubKey(path,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryRights.ReadKey|RegistryRights.SetValue)??root.CreateSubKey(path,true)
            ??throw new IOException("Не удалось открыть режим маркировки в реестре.");
        key.SetValue("Mode",JsonSerializer.Serialize(mode,WireJson.Options),RegistryValueKind.String);
        key.Flush();
    }
}
