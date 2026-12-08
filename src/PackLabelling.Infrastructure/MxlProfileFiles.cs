using System.Text;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

public static class MxlProfileFiles {
    public sealed record BindingSet(string Name, MxlDataProfile? Data);
    public sealed record TemplateBindings(MxlDataProfile Data,int BlowAfterSensorMs,WindowsMediaFormat? WindowsMedia) {
        internal void Validate() {
            Data.Validate();
            WindowsMedia?.Validate();
            if(BlowAfterSensorMs is <0 or >10000)throw new InvalidDataException("Укажите длительность поддува от 0 до 10 000 мс.");
        }
    }

    public static TemplateBindings? ReadForTemplate(EquipmentOptions options,string shared,string template) {
        var path=ArticleTemplateCatalog.InsideShared(options,shared,MxlDataProfiles.TemplateKey(template));
        var file=new FileInfo(Path.ChangeExtension(path,".bindings.json"));
        if(!file.Exists)return null;
        if(file.Length is <1 or >65536||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Недопустимый файл привязок: "+file.Name);
        using var stream=file.OpenRead();
        if(stream.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        var bindings=JsonSerializer.Deserialize<TemplateBindings>(stream,WireJson.Options);
        if(bindings?.Data is null)throw new InvalidDataException("Пустой файл привязок: "+file.Name);
        bindings.Validate();
        return bindings;
    }

    public static void SaveForTemplate(EquipmentOptions options,string root,string template,TemplateBindings bindings) {
        string path=ArticleTemplateCatalog.Inside(options,root,MxlDataProfiles.TemplateKey(template));
        if(!File.Exists(path))throw new FileNotFoundException("Макет не найден.",path);
        bindings.Validate();
        SaveFile(Path.ChangeExtension(path,".bindings.json"),JsonSerializer.SerializeToUtf8Bytes(bindings,WireJson.Options),true);
    }

    private static string SetFileFor(string root,MarkerId marker) =>
        Path.Combine(root,ArticleTemplateCatalog.Folder(marker),".bindings.json");

    public static BindingSet? ReadForKind(string root,MarkerId marker) {
        var file=new FileInfo(SetFileFor(root,marker));
        if(!file.Exists)return null;
        if(file.Length is <1 or >65536||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Недопустимый комплект привязок: "+ArticleTemplateCatalog.Folder(marker));
        using var stream=file.OpenRead();
        if(stream.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        var profile=JsonSerializer.Deserialize<BindingSet>(stream,WireJson.Options)
            ??throw new InvalidDataException("Пустой профиль макета.");
        MxlDataProfiles.RequireName(profile.Name);
        profile.Data?.Validate();
        return profile;
    }

    public static void SaveForKind(string root,MarkerId marker,string name,MxlDataProfile? data) {
        MxlDataProfiles.RequireName(name);
        data?.Validate();
        SaveFile(SetFileFor(root,marker),JsonSerializer.SerializeToUtf8Bytes(new BindingSet(name,data),WireJson.Options),true);
    }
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
        SaveFile(path,Encoding.UTF8.GetBytes(profile.Json()),replace);
    }

    private static void SaveFile(string path,byte[] bytes,bool replace) {
        if(bytes.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    internal static LabelProfile Apply(EquipmentOptions options,string root,MarkerId marker,string template,string? selected,LabelProfile printing,MxlDocument? document=null,TemplateBindings? templateBindings=null) {
        if((templateBindings??ReadForTemplate(options,root,template)) is {} own)
            return own.Data.Apply(printing,document,allowOverrides:true);
        if(ReadForKind(root,marker) is {} assigned)
            return (assigned.Data??new()).Apply(printing,document,allowOverrides:true);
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
