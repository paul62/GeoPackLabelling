using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class ArticleTemplateCatalog(EquipmentOptions options,string root) : IArticleTemplateCatalog {
    public const string RollFolder="Roll";
    public const string PalletFolder="Pallet";
    public static string Folder(MarkerId marker)=>marker==MarkerId.Roll?RollFolder:PalletFolder;

    public static bool IsFor(string file,MarkerId marker) =>
        file.Replace('\\','/').StartsWith(Folder(marker)+"/",StringComparison.OrdinalIgnoreCase);

    internal static string? ErpTemplate(EquipmentOptions options,MarkerId marker,string? roll,string? pallet) {
        if(marker==MarkerId.Roll)return roll;
        if(!string.IsNullOrWhiteSpace(pallet))return pallet;
        return roll is not null&&options.ErpArticles.Templates.TryGetValue(roll,out var mapping)&&
            !string.IsNullOrWhiteSpace(mapping.PalletMxl)?roll:null;
    }

    public ArticleTemplateChoices List(CancellationToken ct) {
        string directory=TemplateStorage.Resolve(options,root);
        if(!Directory.Exists(directory))return new([],[],MxlProfileFiles.Names(options,directory));
        var files=new List<string>();
        foreach(var path in Directory.EnumerateFiles(directory,"*",new EnumerationOptions{
            RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=8
        }).Take(4000)) {
            ct.ThrowIfCancellationRequested();
            if(!Path.GetExtension(path).Equals(".mxl",StringComparison.OrdinalIgnoreCase))continue;
            string file=Path.GetRelativePath(directory,path).Replace('\\','/');
            if(file.Length<=260&&new FileInfo(path).Length is >0 and <=5*1024*1024)files.Add(file);
        }
        string[] choices=files.Order(StringComparer.OrdinalIgnoreCase).Take(500).ToArray();
        return new(choices.Where(f=>IsFor(f,MarkerId.Roll)).ToArray(),choices.Where(f=>IsFor(f,MarkerId.PalletSide1)).ToArray(),
            MxlProfileFiles.Names(options,directory));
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
        if(!options.ErpArticles.Templates.TryGetValue(erp,out var mapped)) {
            if(directory is not null&&!string.IsNullOrWhiteSpace(erp)) {
                string key=MxlDataProfiles.TemplateKey(erp.EndsWith(".mxl",StringComparison.OrdinalIgnoreCase)?erp:erp+".mxl");
                if(!key.Contains('/')) {
                    string scoped=Folder(marker.Id)+"/"+key;
                    if(File.Exists(Path.Combine(directory,scoped)))return Resolve(options,marker,null,scoped);
                }
                bool wrongFolder=IsFor(key,roll?MarkerId.PalletSide1:MarkerId.Roll);
                if(!wrongFolder&&File.Exists(Path.Combine(directory,key)))return Resolve(options,marker,null,key);
            }
            throw new InvalidDataException("Нет макета 1С: "+erp);
        }
        return roll?(mapped.RollMxl,mapped.RollProfile):(mapped.PalletMxl,mapped.PalletProfile);
    }

    internal static string Inside(EquipmentOptions options,string root,string file) {
        if(string.IsNullOrWhiteSpace(file))throw new InvalidDataException("Укажите макет MXL и профиль печати.");
        string directory=Path.TrimEndingDirectorySeparator(TemplateStorage.Resolve(options,root))+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(directory,file));
        if(!path.StartsWith(directory,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Макет или профиль вне каталога.");
        return path;
    }
}
