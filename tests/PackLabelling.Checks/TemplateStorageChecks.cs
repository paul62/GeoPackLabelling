using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class TemplateStorageChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static Task ImportPreservesName() {
        string root=Path.Combine(Path.GetTempPath(),"TemplateImport-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string source=Path.Combine(root,"Макет рулона.MXL");
            string storage=Path.Combine(root,"Templates");
            string relative=Path.Combine("Imported",Path.GetFileName(source));
            string destination=Path.Combine(storage,relative);
            File.WriteAllText(source,"original 1C bytes");
            string? imported=TemplateStorage.Import(storage,source,_=>throw new Exception("A new name prompted for replacement."));
            Check(imported==relative&&File.ReadAllText(destination)=="original 1C bytes","Import changed the name or data.");

            File.WriteAllText(source,"updated 1C bytes");
            int prompts=0;
            bool Confirm(string path,bool answer) {
                Check(path==relative,"Replacement prompt identified a different file.");
                prompts++;
                return answer;
            }
            Check(TemplateStorage.Import(storage,source,path=>Confirm(path,false)) is null&&File.ReadAllText(destination)=="original 1C bytes",
                "Cancelling the prompt modified the existing layout.");
            Check(TemplateStorage.Import(storage,source,path=>Confirm(path,true))==relative&&File.ReadAllText(destination)=="updated 1C bytes",
                "Confirmed replacement did not update the same layout.");
            Check(prompts==2&&Directory.GetFiles(Path.GetDirectoryName(destination)!).Length==1&&File.ReadAllText(source)=="updated 1C bytes",
                "Import created a second layout, left a temporary file or modified the source.");
        } finally {Directory.Delete(root,true);}
        return Task.CompletedTask;
    }

    public static Task SharedMigration() {
        string root=Path.Combine(Path.GetTempPath(),"TemplateStorage-"+Guid.NewGuid().ToString("N"));
        try {
            string service=Path.Combine(root,"application","Service"),shared=Path.Combine(root,"shared","Templates");
            string source=Path.Combine(service,"Templates","Imported","label.mxl");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);File.WriteAllText(source,"original 1C bytes");
            var options=new EquipmentOptions();TemplateStorage.PrepareShared(options,service,shared);
            string copied=Path.Combine(shared,"Imported","label.mxl");
            Check(options.TemplatesDirectory==shared&&File.ReadAllText(copied)==File.ReadAllText(source)&&File.Exists(source),"Shared migration changed the source, relative names or template contents.");
            Check(TemplateStorage.Resolve(options,Path.Combine(root,"other-version"))==shared,"Moving application binaries moved the shared template store.");
            TemplateStorage.PrepareShared(options,service,shared);
            Check(!Directory.EnumerateFiles(shared,"*.migration-*",SearchOption.AllDirectories).Any(),"Migration left unfinished files.");
            File.WriteAllText(source,"changed source");bool conflict=false;
            try{TemplateStorage.PrepareShared(options,service,shared);}catch(IOException){conflict=true;}
            Check(conflict&&File.ReadAllText(copied)=="original 1C bytes"&&File.ReadAllText(source)=="changed source","Migration overwrote a different existing template.");
            string external=Path.Combine(root,"external");var custom=new EquipmentOptions{TemplatesDirectory=external};
            TemplateStorage.PrepareShared(custom,service,Path.Combine(root,"unused"));
            Check(custom.TemplatesDirectory==external&&!Directory.Exists(Path.Combine(root,"unused")),"Migration replaced an explicitly configured external store.");
            Check(TemplateStorage.Resolve(new(){TemplatesDirectory=TemplateStorage.DefaultDirectory},service)==Path.GetFullPath(TemplateStorage.SharedDirectory),"ProgramData template location depends on the executable directory.");
        } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        return Task.CompletedTask;
    }
}
