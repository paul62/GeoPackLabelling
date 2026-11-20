using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class ArticleTemplateCatalog(EquipmentOptions options,string root) : IArticleTemplateCatalog {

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
        return new(choices,choices,MxlProfileFiles.Names(options,directory));
    }

    public void Validate(ArticleTemplateSelection templates,CancellationToken ct) {
        var normalized=ManualArticles.Normalize(templates);
        if(normalized==new ArticleTemplateSelection())return;
        var choices=List(ct);
        foreach(bool local in new[]{false,true})
        foreach(var marker in new[]{MarkerId.Roll,MarkerId.PalletSide1}) {
            var (file,profile)=normalized.For(marker,local);
            if(file is not null&&!choices.Roll.Contains(file,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите доступный макет MXL из списка.");
            if(profile is not null&&!(choices.Profiles??[]).Contains(profile,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите доступный профиль из списка.");
        }
    }

    public ArticleTemplateSelection ForEditor(ArticleEditView article) {
        var saved=article.Templates??new();
        var roll=options.Markers.FirstOrDefault(m=>m.Id==MarkerId.Roll);
        var pallet=options.Markers.FirstOrDefault(m=>m.Id!=MarkerId.Roll);
        var layouts=options.ErpArticles.Templates.GetValueOrDefault(article.Fields.GetValueOrDefault("LabelTemplate")??"");
        string? Mxl(string? file)=>string.Equals(Path.GetExtension(file),".mxl",StringComparison.OrdinalIgnoreCase)?file:null;
        string? Profile(string? file)=>string.IsNullOrEmpty(file)?null:MxlDataProfiles.Assigned(options,file);
        string? autoRoll=saved.AutoRollMxl??Mxl(roll?.TemplateFile);
        string? autoPallet=saved.AutoPalletMxl??Mxl(pallet?.TemplateFile);
        return saved with {
            AutoRollMxl=autoRoll, AutoPalletMxl=autoPallet,
            AutoRollProfile=saved.AutoRollProfile??Profile(Mxl(layouts?.RollMxl)??autoRoll),
            AutoPalletProfile=saved.AutoPalletProfile??Profile(Mxl(layouts?.PalletMxl)??autoPallet),
            RollProfile=saved.RollProfile??Profile(saved.RollMxl),
            PalletProfile=saved.PalletProfile??Profile(saved.PalletMxl)
        };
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
            if(directory is not null&&Path.GetExtension(erp).Equals(".mxl",StringComparison.OrdinalIgnoreCase)) {
                string key=MxlDataProfiles.TemplateKey(erp);
                if(File.Exists(Path.Combine(directory,key)))return Resolve(options,marker,null,key);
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
