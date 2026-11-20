using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using PackLabelling.Contracts;

namespace PackLabelling.Service;

internal sealed class MarkingSettings(string path) {
    public MarkingMode Load() {
        if(!File.Exists(path))return new();
        if(new FileInfo(path).Length>4096)throw new InvalidDataException("Файл состояния маркировки слишком велик.");
        using var document=JsonDocument.Parse(File.ReadAllText(path));
        var root=document.RootElement;
        // Missing or invalid values must never silently enable marking after restart.
        return new(root.GetProperty("rollEnabled").GetBoolean(),root.GetProperty("palletEnabled").GetBoolean(),
            Optional("palletSide1Enabled"),Optional("palletSide2Enabled"));
        bool? Optional(string name)=>root.TryGetProperty(name,out var value)&&value.ValueKind!=JsonValueKind.Null?value.GetBoolean():null;
    }
    public void Save(MarkingMode mode) {
        var directory=new DirectoryInfo(Path.GetDirectoryName(path)!);
        if(!directory.Exists) {
            var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),WindowsIdentity.GetCurrent().User!}.Distinct())
                security.AddAccessRule(new(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            FileSystemAclExtensions.Create(directory,security);
        }
        if((directory.Attributes&FileAttributes.ReparsePoint)!=0)
            directory=directory.ResolveLinkTarget(returnFinalTarget:true) as DirectoryInfo
                ??throw new IOException("Нет доступа к каталогу настроек.");
        string destination=Path.Combine(directory.FullName,Path.GetFileName(path));
        if(File.Exists(destination)&&(File.GetAttributes(destination)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Файл режима маркировки является ссылкой.");
        string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                JsonSerializer.Serialize(stream,mode,WireJson.Options);stream.Flush(true);
            }
            File.Move(temporary,destination,true);
        } finally {if(File.Exists(temporary))File.Delete(temporary);}
    }
}
