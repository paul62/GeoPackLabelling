using Microsoft.Extensions.Logging;
using PackLabelling.Service;

internal static class ServiceDiagnosticChecks {
    private static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
    public static Task EarlyFailuresAndFallback() {
        string root=Path.Combine(Path.GetTempPath(),"PackLabelling-logcheck-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            string blocked=Path.Combine(root,"blocked");File.WriteAllText(blocked,"not a directory");string valid=Path.Combine(root,"logs");
            using var diagnostic=ServiceDiagnostics.Open([blocked,valid]);
            Check(diagnostic.LogPath is not null&&diagnostic.LogPath.StartsWith(valid,StringComparison.Ordinal),"An unavailable main directory prevented file logging.");
            const string connection="Server=fixture;Database=fixture;User ID=fixture;Password=\"sample;password\";";
            diagnostic.Protect(connection);diagnostic.Stage("read-local-sql-equipment-settings");
            Exception inner;
            try{throw new InvalidOperationException("nested failure sample;password");}catch(Exception ex){inner=ex;}
            diagnostic.Failure("startup error "+connection,new InvalidDataException("Password='inline;password'; fatal fixture",inner));
            var logger=diagnostic.CreateLogger("fixture-provider");logger.LogWarning(new IOException("provider failure"),"warning fixture");
            string log=File.ReadAllText(diagnostic.LogPath!);
            Check(log.Contains("pid="+Environment.ProcessId)&&log.Contains("read-local-sql-equipment-settings")&&log.Contains("InvalidDataException")&&log.Contains("InvalidOperationException")&&log.Contains("EarlyFailuresAndFallback"),"Early failure lost its PID, stage, nested exception or stack trace.");
            Check(log.Contains("fixture-provider")&&log.Contains("provider failure"),"Host logging did not reach the independent file.");
            Check(!log.Contains("sample;password")&&!log.Contains("inline;password")&&!log.Contains(connection),"A diagnostic log exposed credentials.");
            using var unavailable=ServiceDiagnostics.Open([blocked]);unavailable.Stage("unwritable");unavailable.Failure("still cannot write",new IOException("fixture"));
            Check(unavailable.LogPath is null,"An unwritable log falsely reported a saved file.");
        } finally {Directory.Delete(root,true);}
        return Task.CompletedTask;
    }
    public static Task ConfigurableFileLogging() {
        string root=Path.Combine(Path.GetTempPath(),"PackLabelling-logsetting-"+Guid.NewGuid().ToString("N"));
        try {
            string disabled=Path.Combine(root,"disabled");
            using(var diagnostic=ServiceDiagnostics.Open([disabled],deferFiles:true)) {
                diagnostic.Stage("reading-settings");
                Check(!Directory.Exists(disabled),"Startup logged before the setting was read.");
                diagnostic.ConfigureFileLogging(false);
                diagnostic.ResolvePendingFileLogging();
                diagnostic.Failure("startup failure");
                diagnostic.CreateLogger("fixture").LogWarning("runtime diagnostic");
                Check(diagnostic.LogPath is null&&!Directory.Exists(disabled),"Disabled diagnostics created a file.");
            }
            string enabled=Path.Combine(root,"enabled");
            using(var diagnostic=ServiceDiagnostics.Open([enabled],deferFiles:true)) {
                diagnostic.Stage("reading-settings");
                diagnostic.ConfigureFileLogging(true);
                diagnostic.CreateLogger("fixture").LogWarning("runtime diagnostic");
                string log=File.ReadAllText(diagnostic.LogPath!);
                Check(log.Contains("reading-settings")&&log.Contains("runtime diagnostic"),"Enabled diagnostics lost startup or runtime lines.");
            }
        } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        return Task.CompletedTask;
    }
    public static Task RotationAndRetention() {
        string root=Path.Combine(Path.GetTempPath(),"PackLabelling-logsize-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            for(int i=0;i<45;i++){string file=Path.Combine(root,"service-old-"+i+".log");File.WriteAllText(file,"old");File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-20));}
            using var diagnostic=ServiceDiagnostics.Open([root],2048);
            Check(Directory.GetFiles(root,"service-old-*.log").Length==0,"Old crash-loop files were not pruned.");
            for(int i=0;i<40;i++)diagnostic.Write("ERROR","record-"+i+" "+new string('x',300));
            Check(File.Exists(diagnostic.LogPath+".previous"),"A large startup/runtime log was not rotated.");
            Check(new FileInfo(diagnostic.LogPath!).Length<=2048&&new FileInfo(diagnostic.LogPath+".previous").Length<=2048,"File diagnostics grew without a size bound.");
            Check(File.ReadAllText(diagnostic.LogPath!).Contains("record-39"),"The last failure was lost on rotation.");
        } finally {Directory.Delete(root,true);}
        return Task.CompletedTask;
    }
}
