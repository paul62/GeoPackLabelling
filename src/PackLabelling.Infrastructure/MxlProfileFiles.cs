using System.Text;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

public static class MxlProfileFiles {
    private static string DirectoryFor(string root)=>Path.Combine(root,"Profiles");
    public static string[] Names(EquipmentOptions options,string root) {
        var directory=DirectoryFor(root);
        var files=Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory,"*.json").Select(path=>Path.GetFileNameWithoutExtension(path))
            : Enumerable.Empty<string>();
        return files.Concat(options.MxlDataProfiles.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string FileFor(string root,string name) {
        MxlDataProfiles.RequireName(name);
        if(name!=name.Trim()||name.EndsWith('.')||name.IndexOfAny(['<','>',':','"','/','\\','|','?','*'])>=0)
            throw new InvalidDataException("Укажите имя профиля без символов пути.");
        return Path.Combine(DirectoryFor(root),name+".json");
    }

    public static string Read(EquipmentOptions options,string root,string name) {
        string path=FileFor(root,name);
        var file=new FileInfo(path);
        if(file.Exists) {
            if(file.Length is <1 or >65536||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Недопустимый файл профиля: "+name);
            using var stream=file.OpenRead();
            if(stream.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
            using var reader=new StreamReader(stream);
            return MxlDataProfile.Read(reader.ReadToEnd()).Json();
        }
        return options.MxlDataProfiles.TryGetValue(name,out var saved)?saved:
            throw new InvalidDataException("Профиль данных не найден: "+name);
    }

    public static void Save(string root,string name,string json,bool replace=true) {
        string path=FileFor(root,name);
        var profile=MxlDataProfile.Read(json);
        profile.Validate();
        byte[] bytes=Encoding.UTF8.GetBytes(profile.Json());
        if(bytes.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        Directory.CreateDirectory(DirectoryFor(root));
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllBytes(temporary,bytes);
            try {File.Move(temporary,path,replace);}
            catch(IOException) when(!replace&&File.Exists(path)) { }
        } finally {File.Delete(temporary);}
    }

    public static void Migrate(EquipmentOptions options,string root) {
        foreach(var (name,json) in options.MxlDataProfiles)
            if(!File.Exists(FileFor(root,name)))Save(root,name,json,replace:false);
    }

    internal static LabelProfile Apply(EquipmentOptions options,string root,string template,string? selected,LabelProfile printing,MxlDocument? document=null) {
        string? name=selected??MxlDataProfiles.Assigned(options,template);
        if(name is null) {
            if(options.MxlTemplateProfiles.Count>0&&options.MxlDataProfiles.Count>0)
                throw new InvalidDataException("Макету «"+template+"» не назначен профиль данных.");
            return printing;
        }
        var data=MxlDataProfile.Read(Read(options,root,name));
        data.Validate();
        return data.Apply(printing,document,allowOverrides:true);
    }
}
