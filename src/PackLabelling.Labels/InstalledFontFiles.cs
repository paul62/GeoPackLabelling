using Microsoft.Win32;

namespace PackLabelling.Labels;

internal static class InstalledFontFiles {
    private static readonly string[] Extensions=[".ttf",".otf",".ttc",".otc"];
    public static IEnumerable<string> Read(bool includeUser=true,bool includeBundled=true) {
        var result=new List<string>();
        string system=Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","Windows","Fonts");
        string[] folders=[system,includeUser?user:"",
            includeBundled?Path.Combine(AppContext.BaseDirectory,"Fonts"):"",
            includeBundled?Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))??AppContext.BaseDirectory,"Fonts"):""];
        if(OperatingSystem.IsWindows()) {
            foreach(var hive in includeUser?new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine}:new[]{RegistryHive.LocalMachine})foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}) {
                try {
                    using var root=RegistryKey.OpenBaseKey(hive,view);
                    using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts",writable:false);
                    if(key is null)continue;
                    foreach(string name in key.GetValueNames()) {
                        if(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)continue;
                        string value=Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                        if(Path.IsPathRooted(value))Add(value,result);
                        else foreach(string folder in folders.Where(f=>!string.IsNullOrWhiteSpace(f)))Add(Path.Combine(folder,value),result);
                    }
                } catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or ArgumentException){}
            }
        }
        foreach(string folder in folders.Where(f=>!string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase)) {
            Scan(folder,result);
            try {foreach(string child in Directory.EnumerateDirectories(folder).Take(128))Scan(child,result);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase);
    }
    private static void Scan(string directory,List<string> result) {
        try {foreach(string file in Directory.EnumerateFiles(directory).Take(4096))Add(file,result);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    private static void Add(string path,List<string> result) {
        // Reading an unavailable network font must not block a local preview.
        if(path.StartsWith(@"\\",StringComparison.Ordinal)||!Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))return;
        if(File.Exists(path))result.Add(path);
    }
}
