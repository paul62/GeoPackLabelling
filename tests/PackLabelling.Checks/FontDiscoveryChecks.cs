using Microsoft.Win32;
using PackLabelling.Labels;
using SkiaSharp;

internal static class FontDiscoveryChecks {
    private const string Family="PackLabelling Fixture";
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static string DirectoryForTest(){string p=Path.Combine(Path.GetTempPath(),"PackLabelling-font-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(p);return p;}
    private static void Cleanup(string p){try{Directory.Delete(p,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    public static Task RenamedFilesAndCache() {
        string dir=DirectoryForTest();
        try {
            string regular=Path.Combine(dir,"user-font (27).ttf"),bold=Path.Combine(dir,"another-name.ttf");
            File.WriteAllBytes(regular,SyntheticFonts.Regular());File.WriteAllBytes(bold,SyntheticFonts.Bold());int reads=0;
            using(var direct=SKTypeface.FromFile(bold))Check(direct is not null&&direct.FamilyName==Family&&direct.IsBold,"Native font fixture metadata: "+(direct is null?"file rejected":direct.FamilyName+" / bold="+direct.IsBold));
            using var resolver=new MxlFontResolver(()=>{reads++;return new[]{regular,bold};},_=>null);
            var spec=new MxlFont(Family,8,true,false);var face=resolver.Get(spec);
            Check(face.FamilyName==Family&&face.IsBold&&!face.IsItalic,"An installed file's name determined its family or style.");
            Check(ReferenceEquals(face,resolver.Get(spec with{Points=14}))&&reads==1,"Every MXL cell re-enumerated the installed font files.");
        } finally{Cleanup(dir);}
        return Task.CompletedTask;
    }
    public static Task CollectionsAndMissingStyles() {
        string dir=DirectoryForTest();
        try {
            string path=Path.Combine(dir,"shared-fonts.ttc");File.WriteAllBytes(path,SyntheticFonts.Collection());
            int index=0;
            foreach(var expected in new[]{(false,false),(true,false),(false,true),(true,true)}) {
                using var direct=SKTypeface.FromFile(path,index++);
                Check(direct is not null&&direct.FamilyName==Family&&direct.IsBold==expected.Item1&&direct.IsItalic==expected.Item2,
                    "Native TTC fixture face "+(index-1)+": "+(direct is null?"file rejected":direct.FamilyName+" / bold="+direct.IsBold+" / italic="+direct.IsItalic));
            }
            using(var resolver=new MxlFontResolver(()=>new[]{path},_=>null))foreach(var style in new[]{(false,false),(true,false),(false,true),(true,true)}) {
                var face=resolver.Get(new(Family,8,style.Item1,style.Item2));
                Check(face.FamilyName==Family&&face.IsBold==style.Item1&&face.IsItalic==style.Item2,"A TTC collection lost a non-zero face index.");
            }
            string regular=Path.Combine(dir,"regular.ttf");File.WriteAllBytes(regular,SyntheticFonts.Regular());
            using(var missing=new MxlFontResolver(()=>new[]{regular},_=>null)) {
                bool failed=false;try{missing.Get(new(Family,8,true,false));}catch(InvalidDataException ex){failed=ex.Message.Contains("жирное",StringComparison.Ordinal)&&ex.Message.Contains("обычное",StringComparison.Ordinal);}
                Check(failed,"Missing bold was silently replaced by regular or gave no style diagnostic.");
            }
            // A fresh preview must discover files installed since the previous failure.
            using var afterInstall=new MxlFontResolver(()=>new[]{path},_=>null);
            Check(afterInstall.Get(new(Family,8,true,false)).IsBold,"A failed lookup was cached across previews.");
            using var unrelated=new MxlFontResolver(()=>new[]{regular,path},_=>null);
            bool rejected=false;try{unrelated.Get(new("Arial Narrow",8,true,false));}catch(InvalidDataException ex){rejected=ex.Message.Contains("Install-Arial-Narrow.cmd",StringComparison.Ordinal);}
            Check(rejected,"An arbitrary condensed font was substituted for Arial Narrow.");
            Check(MxlFontResolver.FamilyMatches("Arial Narrow","Arial",3)&&!MxlFontResolver.FamilyMatches("Arial Narrow","Arial",5)&&!MxlFontResolver.FamilyMatches("Arial Narrow","PT Sans Narrow",3),"DirectWrite width alias accepted ordinary Arial or an unrelated font.");
        } finally{Cleanup(dir);}
        return Task.CompletedTask;
    }
    public static Task UserRegistryRegistration() {
        if(!OperatingSystem.IsWindows())return Task.CompletedTask;
        string dir=DirectoryForTest(),name="PackLabelling Font Discovery "+Guid.NewGuid().ToString("N")+" (TrueType)";
        using var key=Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts",writable:true);
        try {
            string path=Path.Combine(dir,"registered-under-another-name.ttf");File.WriteAllBytes(path,SyntheticFonts.Bold());key.SetValue(name,path,RegistryValueKind.String);
            // Avoid the system font manager deliberately: the registry path must work
            // even when DirectWrite's current font collection has not refreshed yet.
            using var resolver=new MxlFontResolver(system:_=>null);
            var face=resolver.Get(new(Family,8,true,false));
            Check(face.FamilyName==Family&&face.IsBold,"The current user's absolute font registration was ignored.");
        } finally{key.DeleteValue(name,throwOnMissingValue:false);Cleanup(dir);}
        return Task.CompletedTask;
    }
}
