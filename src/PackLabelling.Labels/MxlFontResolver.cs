using SkiaSharp;

namespace PackLabelling.Labels;

public static class MxlFontResolver {
    public static SKTypeface Resolve(MxlFont spec,bool allowSubstitution=false) {
        var weight=spec.Bold?SKFontStyleWeight.Bold:SKFontStyleWeight.Normal;
        var slant=spec.Italic?SKFontStyleSlant.Italic:SKFontStyleSlant.Upright;
        bool narrow=spec.Family.Equals("Arial Narrow",StringComparison.OrdinalIgnoreCase);
        var face=SKTypeface.FromFamilyName(spec.Family,weight,narrow?SKFontStyleWidth.Condensed:SKFontStyleWidth.Normal,slant);
        if(face is not null&&face.FamilyName.Equals(spec.Family,StringComparison.OrdinalIgnoreCase)&&(!narrow||(face.IsBold==spec.Bold&&face.IsItalic==spec.Italic)))return face;
        if(!narrow)return face??throw new InvalidDataException("Не найден шрифт: "+spec.Family);
        // Some Windows font managers do not expose Office's separate Arial Narrow family.
        // Load the installed original face directly, preserving width, weight and slant.
        string filename=spec.Bold?(spec.Italic?"ARIALNBI.TTF":"ARIALNB.TTF"):(spec.Italic?"ARIALNI.TTF":"ARIALN.TTF");
        string[] folders=[Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","Windows","Fonts"),
            Path.Combine(AppContext.BaseDirectory,"Fonts")];
        foreach(string folder in folders.Where(Directory.Exists)) {
            string? path=Directory.EnumerateFiles(folder).FirstOrDefault(p=>Path.GetFileName(p).Equals(filename,StringComparison.OrdinalIgnoreCase));
            if(path is null)continue;
            var original=SKTypeface.FromFile(path);
            if(original is not null&&original.FamilyName.Equals(spec.Family,StringComparison.OrdinalIgnoreCase)&&original.IsBold==spec.Bold&&original.IsItalic==spec.Italic){face?.Dispose();return original;}
            original?.Dispose();
        }
        if(allowSubstitution&&face is not null)return face;
        face?.Dispose();
        throw new InvalidDataException("Не установлен исходный шрифт Arial Narrow ("+filename+"). Запустите Install-Arial-Narrow.cmd, выберите папку с лицензированными файлами Arial Narrow и перезапустите приложение и службу. Автоматическая замена в просмотре отключена.");
    }
}
