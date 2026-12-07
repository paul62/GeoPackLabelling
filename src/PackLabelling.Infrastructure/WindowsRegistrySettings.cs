using Microsoft.Win32;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PackLabelling.Contracts;

namespace PackLabelling.Infrastructure;

[SupportedOSPlatform("windows")]
public sealed class WindowsRegistrySettings {
    public const string KeyPath=@"SOFTWARE\PackLabelling\Configuration";
    public static string MarkingKey(string station) => @"SOFTWARE\PackLabelling\MarkingMode\"+
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(station)));
    private readonly string _path;
    public WindowsRegistrySettings(string path=KeyPath) {
        if(path!=KeyPath&&!path.StartsWith(@"SOFTWARE\PackLabelling.Tests\",StringComparison.Ordinal))throw new ArgumentException("Invalid configuration key.");
        _path=path;
    }
    private static readonly byte[] Entropy=Encoding.UTF8.GetBytes("PackLabelling.Configuration.v1");
    public static bool IsAdministrator {get{using var identity=WindowsIdentity.GetCurrent();return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}}
    public static string ReadPipeName() {
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(@"SOFTWARE\PackLabelling",false);
        return key?.GetValue("PipeName") is string name&&!string.IsNullOrWhiteSpace(name)&&name.Length<=100&&!name.Contains('\\')?name:"PackLabelling.Equipment";
    }
    public static void RequireAdministrator(){if(!IsAdministrator)throw new UnauthorizedAccessException("Настройки доступны только администратору компьютера. Подтвердите повышение прав Windows.");}
    public RegisteredApplicationSettings? Read(bool pending=false) {
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(_path,false);if(key is null)return null;
        object? value=key.GetValue(pending?"PendingLocalRecovery":"Active");if(value is null)return null;
        if(value is not byte[] cipher||cipher.Length is <1 or >1048576)throw new InvalidDataException("Настройки реестра повреждены.");
        byte[] plain=ProtectedData.Unprotect(cipher,Entropy,DataProtectionScope.LocalMachine);
        try {
            var settings=JsonSerializer.Deserialize<RegisteredApplicationSettings>(plain,WireJson.Options)??throw new InvalidDataException("Пустые настройки реестра.");
            if(settings.Version!=1)throw new InvalidDataException("Неизвестная версия настроек реестра.");
            return settings;
        } finally {CryptographicOperations.ZeroMemory(plain);}
    }
    private const string PublicKey=@"SOFTWARE\PackLabelling\SettingsView";
    public static RegisteredApplicationSettings? ReadPublic() {
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(PublicKey,false);
        return key?.GetValue("View") is string json?JsonSerializer.Deserialize<RegisteredApplicationSettings>(json,WireJson.Options):null;
    }
    public static void PublishPublic(RegisteredApplicationSettings settings) {
        RequireAdministrator();
        var publicSettings=settings.ReadOnlyView();
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        root.CreateSubKey(PublicKey,true)?.Dispose();
        using var key=root.OpenSubKey(PublicKey,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryRights.FullControl)
            ??throw new IOException("Не удалось сохранить копию настроек для просмотра.");
        var acl=new RegistrySecurity();
        acl.SetAccessRuleProtection(true,false);
        var admin=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
        acl.SetOwner(admin);
        acl.AddAccessRule(new RegistryAccessRule(admin,RegistryRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),RegistryRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid,null),RegistryRights.ReadKey,AccessControlType.Allow));
        key.SetAccessControl(acl);
        if(key.GetValue("View") is string current&&JsonSerializer.Deserialize<RegisteredApplicationSettings>(current,WireJson.Options)?.Revision>publicSettings.Revision)
            return;
        key.SetValue("View",JsonSerializer.Serialize(publicSettings,WireJson.Options),RegistryValueKind.String);
    }
    public void Save(RegisteredApplicationSettings settings,long expectedRevision) {
        RequireAdministrator();settings.Validate();
        using var mutex=new Mutex(false,@"Global\PackLabelling.Configuration");
        bool owned=false;
        try {
            try{owned=mutex.WaitOne(TimeSpan.FromSeconds(10));}catch(AbandonedMutexException){owned=true;}
            if(!owned)throw new IOException("Настройки сохраняются в другом окне. Повторите позже.");
            var current=Read();if((current?.Revision??0)!=expectedRevision)throw new InvalidOperationException("Настройки уже изменены. Нажмите «Обновить».");
            settings.Revision=checked(expectedRevision+1);Write(settings,"Active");
            if(_path==KeyPath)PublishPublic(settings);
        } finally {if(owned)mutex.ReleaseMutex();}
    }
    public void StageRecovery(RegisteredApplicationSettings settings){RequireAdministrator();Write(settings,"PendingLocalRecovery");}
    private void Write(RegisteredApplicationSettings settings,string valueName) {
        RequireAdministrator();
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        root.CreateSubKey(_path,true)?.Dispose();
        using var key=root.OpenSubKey(_path,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryRights.FullControl)??throw new IOException("Не удалось открыть раздел настроек реестра.");
        var readers=key.GetAccessControl(AccessControlSections.Access).GetAccessRules(true,false,typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().Where(r=>r.AccessControlType==AccessControlType.Allow).Select(r=>r.IdentityReference).Distinct().ToArray();
        var acl=new RegistrySecurity();acl.SetAccessRuleProtection(true,false);acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
        foreach(var reader in readers)acl.AddAccessRule(new RegistryAccessRule(reader,RegistryRights.ReadKey,InheritanceFlags.ContainerInherit,PropagationFlags.None,AccessControlType.Allow));
        foreach(var sid in new[]{new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
            acl.AddAccessRule(new RegistryAccessRule(sid,RegistryRights.FullControl,InheritanceFlags.ContainerInherit,PropagationFlags.None,AccessControlType.Allow));
        using var identity=WindowsIdentity.GetCurrent();
        if(identity.User is {} user)acl.AddAccessRule(new RegistryAccessRule(user,RegistryRights.ReadKey,InheritanceFlags.ContainerInherit,PropagationFlags.None,AccessControlType.Allow));
        using(var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PackLabelling.Equipment")) {
            if(service?.GetValue("ObjectName") is string account&&account.Length>0&&account is not ("LocalSystem" or @"NT AUTHORITY\SYSTEM")) {
                var sid=(SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
                acl.AddAccessRule(new RegistryAccessRule(sid,RegistryRights.ReadKey,InheritanceFlags.ContainerInherit,PropagationFlags.None,AccessControlType.Allow));
            }
        }
        key.SetAccessControl(acl);
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(settings,WireJson.Options);
        try {
            if(plain.Length>786432)throw new InvalidDataException("Настройки слишком велики.");
            var cipher=ProtectedData.Protect(plain,Entropy,DataProtectionScope.LocalMachine);
            if(valueName=="Active"&&key.GetValue("Active") is byte[] previous)key.SetValue("Previous",previous,RegistryValueKind.Binary);
            key.SetValue(valueName,cipher,RegistryValueKind.Binary);key.Flush();
            if(valueName=="Active"&&_path==KeyPath) {
                using var metadata=root.OpenSubKey(@"SOFTWARE\PackLabelling",true)??throw new IOException("Не удалось сохранить имя канала приложения.");
                metadata.SetValue("PipeName",settings.Application.PipeName,RegistryValueKind.String);metadata.Flush();
                using var mode=root.CreateSubKey(MarkingKey(settings.Application.StationId),true)
                    ??throw new IOException("Не удалось создать раздел режима маркировки.");
                var modeAcl=new RegistrySecurity();
                modeAcl.SetAccessRuleProtection(true,false);
                foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})
                    modeAcl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(sid,null),RegistryRights.FullControl,
                        InheritanceFlags.None,PropagationFlags.None,AccessControlType.Allow));
                using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PackLabelling.Equipment");
                if(service?.GetValue("ObjectName") is string account&&account.Length>0&&account is not ("LocalSystem" or @"NT AUTHORITY\SYSTEM"))
                    modeAcl.AddAccessRule(new RegistryAccessRule((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier)),
                        RegistryRights.ReadKey|RegistryRights.SetValue,InheritanceFlags.None,PropagationFlags.None,AccessControlType.Allow));
                mode.SetAccessControl(modeAcl);
            }
        } finally {CryptographicOperations.ZeroMemory(plain);}
    }
}
