using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class ArticleTemplateCatalog(EquipmentOptions options,string root) : IArticleTemplateCatalog {
    public const string RollFolder="Roll";
    public const string PalletFolder="Pallet";
    public static string Folder(MarkerId marker)=>marker==MarkerId.Roll?RollFolder:PalletFolder;

    public static bool IsFor(string file,MarkerId marker) =>
        file.Replace('\\','/').StartsWith(Folder(marker)+"/",StringComparison.OrdinalIgnoreCase);

    public static string DirectoryFor(EquipmentOptions options,string shared,MarkerId marker) {
        string configured=marker==MarkerId.Roll?options.RollTemplatesDirectory:options.PalletTemplatesDirectory;
        return string.IsNullOrWhiteSpace(configured)?Path.Combine(shared,Folder(marker)):
            Path.GetFullPath(Path.Combine(shared,Environment.ExpandEnvironmentVariables(configured.Trim())));
    }

    public ArticleTemplateChoices List(CancellationToken ct) {
        string directory=TemplateStorage.Resolve(options,root);
        return new(ListFor(MarkerId.Roll),ListFor(MarkerId.PalletSide1),
            MxlProfileFiles.Names(options,directory));
        string[] ListFor(MarkerId marker) {
            string folder=DirectoryFor(options,directory,marker);
            if(!Directory.Exists(folder))return [];
            var files=new List<string>();
            foreach(var path in Directory.EnumerateFiles(folder,"*",new EnumerationOptions{
                RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8
            }).Take(4000)) {
                ct.ThrowIfCancellationRequested();
                if(!Path.GetExtension(path).Equals(".mxl",StringComparison.OrdinalIgnoreCase))continue;
                string file=Folder(marker)+"/"+Path.GetRelativePath(folder,path).Replace('\\','/');
                if(file.Length<=260&&new FileInfo(path).Length is >0 and <=5*1024*1024)files.Add(file);
            }
            return files.Order(StringComparer.OrdinalIgnoreCase).Take(500).ToArray();
        }
    }

    public void Validate(ArticleTemplateSelection templates,CancellationToken ct) {
        var normalized=ManualArticles.Normalize(templates);
        if(normalized==new ArticleTemplateSelection())return;
        var choices=List(ct);
        foreach(bool local in new[]{false,true})
        foreach(var marker in new[]{MarkerId.Roll,MarkerId.PalletSide1}) {
            var (file,profile)=normalized.For(marker,local);
            if(file is not null) {
                var files=marker==MarkerId.Roll?choices.Roll:choices.Pallet;
                bool legacy=!IsFor(file,MarkerId.Roll)&&!IsFor(file,MarkerId.PalletSide1)&&File.Exists(Inside(options,root,file));
                if(!legacy&&!files.Contains(file,StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Выберите доступный макет MXL для этого типа изделия.");
            }
            if(profile is not null&&MxlProfileFiles.ReadForKind(TemplateStorage.Resolve(options,root),marker) is null&&
                !(choices.Profiles??[]).Contains(profile,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите доступный профиль из списка.");
        }
    }

    public ArticleTemplateSelection ForEditor(ArticleEditView article) {
        var saved=article.Templates??new();
        var roll=options.Markers.FirstOrDefault(m=>m.Id==MarkerId.Roll);
        var pallet=options.Markers.FirstOrDefault(m=>m.Id!=MarkerId.Roll);
        var layouts=options.ErpArticles.Templates.GetValueOrDefault(article.Fields.GetValueOrDefault("LabelTemplate")??"");
        string? Mxl(string? file)=>string.Equals(Path.GetExtension(file),".mxl",StringComparison.OrdinalIgnoreCase)?file:null;
        string? autoRoll=saved.AutoRollMxl??Mxl(roll?.TemplateFile);
        string? autoPallet=saved.AutoPalletMxl??Mxl(pallet?.TemplateFile);
        return saved with {AutoRollMxl=Mxl(layouts?.RollMxl)??autoRoll,AutoPalletMxl=Mxl(layouts?.PalletMxl)??autoPallet};
    }

    internal static (string Template,string Profile) Resolve(EquipmentOptions options,MarkerOptions marker,string? erp,string? manual,string? automatic=null,string? directory=null) {
        bool roll=marker.Id==MarkerId.Roll;
        if(string.IsNullOrWhiteSpace(manual)&&string.IsNullOrWhiteSpace(erp))manual=automatic;
        if(!string.IsNullOrWhiteSpace(manual)) {
            string key=MxlDataProfiles.TemplateKey(manual);
            bool Same(string configured)=>key.Equals(configured.Replace('\\','/'),StringComparison.OrdinalIgnoreCase);
            if(Same(marker.TemplateFile)&&!string.IsNullOrWhiteSpace(marker.MxlProfileFile))return(key,marker.MxlProfileFile);
            var profiles=options.ErpArticles.Templates.Values.Where(t=>Same(roll?t.RollMxl:t.PalletMxl))
                .Select(t=>roll?t.RollProfile:t.PalletProfile).Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToArray();
            if(profiles.Length>1)throw new InvalidDataException("Для макета указано несколько профилей печати.");
            return(key,profiles.SingleOrDefault()??Path.ChangeExtension(key,".profile.json"));
        }
        if(string.IsNullOrWhiteSpace(erp))return(marker.TemplateFile,marker.MxlProfileFile);
        if(directory is not null&&ScopedFile(options,directory,marker.Id,erp) is {} scopedFile)
            return Resolve(options,marker,null,scopedFile);
        bool legacyCatalog=string.IsNullOrWhiteSpace(roll?options.RollTemplatesDirectory:options.PalletTemplatesDirectory);
        if(legacyCatalog&&options.ErpArticles.Templates.TryGetValue(erp,out var mapped)) {
            var assignment=roll?(mapped.RollMxl,mapped.RollProfile):(mapped.PalletMxl,mapped.PalletProfile);
            if(!string.IsNullOrWhiteSpace(assignment.Item1))return assignment;
        }
        if(roll&&legacyCatalog&&directory is not null) {
            string key=MxlDataProfiles.TemplateKey(erp.EndsWith(".mxl",StringComparison.OrdinalIgnoreCase)?erp:erp+".mxl");
            if(!IsFor(key,MarkerId.PalletSide1)&&File.Exists(InsideShared(options,directory,key)))
                return Resolve(options,marker,null,key);
        }
        throw new InvalidDataException("Нет макета "+(roll?"рулона: "+erp:"поддона: "+PalletName(erp)));
    }

    private static string PalletName(string name) =>
        name.StartsWith("УЛ_",StringComparison.OrdinalIgnoreCase)?name:"УЛ_"+name;

    private static string? ScopedFile(EquipmentOptions options,string shared,MarkerId marker,string name) {
        if(string.IsNullOrWhiteSpace(name)||name.IndexOfAny(['\\','/',':'])>=0)return null;
        string file=name.Trim();
        if(!file.EndsWith(".mxl",StringComparison.OrdinalIgnoreCase))file+=".mxl";
        if(marker!=MarkerId.Roll)file=PalletName(file);
        string key=Folder(marker)+"/"+file;
        return File.Exists(InsideShared(options,shared,key))?key:null;
    }

    public static string Inside(EquipmentOptions options,string root,string file)=>
        InsideShared(options,TemplateStorage.Resolve(options,root),file);

    internal static string InsideShared(EquipmentOptions options,string shared,string file) {
        if(string.IsNullOrWhiteSpace(file))throw new InvalidDataException("Укажите макет MXL и профиль печати.");
        string key=file.Replace('\\','/');
        if(key.Contains(':')||key.Split('/').Any(part=>part is "" or "." or ".."))
            throw new InvalidDataException("Укажите файл внутри каталога макетов.");
        bool roll=IsFor(key,MarkerId.Roll),pallet=IsFor(key,MarkerId.PalletSide1);
        string directory=Path.TrimEndingDirectorySeparator(roll||pallet?
            DirectoryFor(options,shared,roll?MarkerId.Roll:MarkerId.PalletSide1):shared)+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(directory,roll||pallet?key[(key.IndexOf('/')+1)..]:key));
        if(!path.StartsWith(directory,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Макет или профиль вне каталога.");
        return path;
    }
}
