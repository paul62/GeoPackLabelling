using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public static class TemplateStorage {
    public const string DefaultDirectory="%ProgramData%/PackLabelling/Templates";
    public static string SharedDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"PackLabelling","Templates");
    public static string Resolve(EquipmentOptions options,string serviceDirectory)=>
        options.TemplatesDirectory.Equals(DefaultDirectory,StringComparison.OrdinalIgnoreCase)?Path.GetFullPath(SharedDirectory):
        Path.GetFullPath(Path.Combine(serviceDirectory,Environment.ExpandEnvironmentVariables(options.TemplatesDirectory)));

    public static string? Import(string root,string source,Func<string,bool> confirmReplace) {
        const int maxBytes=20*1024*1024;
        if(new FileInfo(source).Length>maxBytes)throw new InvalidDataException("Макет превышает 20 МБ.");

        string name=Path.GetFileName(source);
        string relative=Path.Combine("Imported",name);
        string destination=Path.Combine(root,relative);
        bool replace=File.Exists(destination);
        if(replace&&!confirmReplace(relative))return null;

        string folder=Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(folder);
        string temporary=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try {
            File.Copy(source,temporary);
            if(new FileInfo(temporary).Length>maxBytes)throw new InvalidDataException("Макет превышает 20 МБ.");
            File.Move(temporary,destination,overwrite:replace);
        } finally {
            if(File.Exists(temporary))File.Delete(temporary);
        }
        return relative;
    }

    // Production startup and the administrator editor upgrade the old default only.
    // Explicit external paths remain authoritative. Nothing is removed from the old store.
    public static void PrepareShared(EquipmentOptions options,string serviceDirectory,string? sharedDirectory=null) {
        string configured=options.TemplatesDirectory.Replace('\\','/').TrimEnd('/');
        string target=Path.GetFullPath(sharedDirectory??SharedDirectory);
        bool legacy=configured.Equals("Templates",StringComparison.OrdinalIgnoreCase);
        if(!legacy&&!configured.Equals(DefaultDirectory,StringComparison.OrdinalIgnoreCase)&&
            !Resolve(options,serviceDirectory).Equals(target,StringComparison.OrdinalIgnoreCase))return;
        Directory.CreateDirectory(target);
        string old=Path.GetFullPath(Path.Combine(serviceDirectory,"Templates"));
        if(!old.Equals(target,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(old)) {
            var files=Directory.EnumerateFiles(old,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=16}).ToArray();
            // Detect different files before copying anything; never overwrite an existing template.
            foreach(string file in files) {
                string destination=Path.Combine(target,Path.GetRelativePath(old,file));
                if(File.Exists(destination)&&!Same(file,destination))throw new IOException("В общем хранилище уже есть другой файл: "+destination+". Согласуйте версии макета; файлы не перезаписаны.");
            }
            foreach(string file in files) {
                string destination=Path.Combine(target,Path.GetRelativePath(old,file));
                if(File.Exists(destination))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string temporary=destination+".migration-"+Guid.NewGuid().ToString("N");
                try {
                    File.Copy(file,temporary);
                    try{File.Move(temporary,destination);}catch(IOException) when(File.Exists(destination)&&Same(file,destination)){ }
                } finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
        }
        if(OperatingSystem.IsWindows())AllowUsersToRead(target);
        Directory.CreateDirectory(Path.Combine(target,ArticleTemplateCatalog.RollFolder));
        Directory.CreateDirectory(Path.Combine(target,ArticleTemplateCatalog.PalletFolder));
        options.TemplatesDirectory=target;
    }
    private static bool Same(string first,string second) {
        if(new FileInfo(first).Length!=new FileInfo(second).Length)return false;
        using var a=File.OpenRead(first);using var b=File.OpenRead(second);
        return SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AllowUsersToRead(string directory) {
        var info=new DirectoryInfo(directory);var acl=info.GetAccessControl();
        var users=new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid,null);
        if(acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r=>r.IdentityReference==users&&r.AccessControlType==AccessControlType.Allow&&
            (r.FileSystemRights&FileSystemRights.ReadAndExecute)==FileSystemRights.ReadAndExecute&&
            (r.InheritanceFlags&(InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit))==(InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit)&&r.PropagationFlags==PropagationFlags.None))return;
        acl.AddAccessRule(new(users,FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        info.SetAccessControl(acl);
    }
}
