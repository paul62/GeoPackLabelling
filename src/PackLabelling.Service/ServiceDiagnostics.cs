using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PackLabelling.Service;

// Independent of JSON, registry, SQL, the host and Windows Event Log.
// Startup stages are buffered until the settings enable or suppress file writes.
internal sealed class ServiceDiagnostics : ILoggerProvider {
    private readonly object _gate=new();
    private readonly string[] _directories;
    private readonly HashSet<string> _secrets=new(StringComparer.Ordinal);
    private readonly string _fileName="service-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+Environment.ProcessId+"-"+Guid.NewGuid().ToString("N")[..8]+".log";
    private readonly long _maximumBytes;
    private readonly Queue<LogEntry> _startup=new();
    private bool? _writeFiles;
    private sealed record LogEntry(DateTimeOffset Time,string Stage,string Level,string Body);
    private string _stage="managed-entry";
    private string? _logPath;
    private bool _eventsAttached;
    internal string? LogPath {get{lock(_gate)return _logPath;}}
    internal bool FileLoggingEnabled {get{lock(_gate)return _writeFiles!=false;}}
    private ServiceDiagnostics(string[] directories,long maximumBytes,bool deferFiles){_directories=directories;_maximumBytes=maximumBytes;_writeFiles=deferFiles?null:true;}
    internal static ServiceDiagnostics Open(IEnumerable<string>? directories=null,long maximumBytes=2*1024*1024,bool deferFiles=false) {
        var candidates=directories?.ToArray();
        if(candidates is null) {
            var paths=new List<string>();
            try{paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"PackLabelling","Logs"));}catch(Exception) { }
            paths.Add(Path.Combine(AppContext.BaseDirectory,"Logs"));
            try{paths.Add(Path.Combine(Path.GetTempPath(),"PackLabelling","Logs"));}catch(Exception) { }
            candidates=paths.ToArray();
        }
        var result=new ServiceDiagnostics(candidates,maximumBytes,deferFiles);
        result.Write("INFO","Process entry; version="+typeof(ServiceDiagnostics).Assembly.GetName().Version+"; base="+AppContext.BaseDirectory);
        return result;
    }
    internal void AttachProcessEvents() {
        if(_eventsAttached)return;_eventsAttached=true;
        AppDomain.CurrentDomain.UnhandledException+=Unhandled;
        AppDomain.CurrentDomain.ProcessExit+=Exiting;
        TaskScheduler.UnobservedTaskException+=Unobserved;
    }
    private void Unhandled(object sender,UnhandledExceptionEventArgs e)=>Failure("Unhandled exception; terminating="+e.IsTerminating,e.ExceptionObject as Exception);
    private void Unobserved(object? sender,UnobservedTaskExceptionEventArgs e)=>Write("ERROR","Unobserved task exception",e.Exception);
    private void Exiting(object? sender,EventArgs e){ResolvePendingFileLogging();Write("EXIT","Process exit; code="+Environment.ExitCode);}
    internal void Stage(string stage) {lock(_gate){_stage=stage;Write("STAGE",stage);}}
    internal void Protect(params string?[] values) {
        lock(_gate)foreach(string value in values.Where(v=>!string.IsNullOrWhiteSpace(v)).Cast<string>()) {
            _secrets.Add(value);
            try {
                var builder=new DbConnectionStringBuilder{ConnectionString=value};
                foreach(string key in builder.Keys)if(key.Equals("Password",StringComparison.OrdinalIgnoreCase)||key.Equals("Pwd",StringComparison.OrdinalIgnoreCase)||key.Replace(" ","").Equals("AccessToken",StringComparison.OrdinalIgnoreCase)) {
                    string secret=Convert.ToString(builder[key],System.Globalization.CultureInfo.InvariantCulture)??"";
                    if(secret.Length>0)_secrets.Add(secret);
                }
            } catch(ArgumentException) { }
        }
    }
    internal string Sanitize(string text) {
        lock(_gate) {
            foreach(string secret in _secrets.OrderByDescending(s=>s.Length))text=text.Replace(secret,"[скрыто]",StringComparison.Ordinal);
            text=Regex.Replace(text,@"\b(password|pwd|access[ _]?token)\s*[:=]\s*(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|[^;\r\n]*)",m=>m.Groups[1].Value+"=[скрыто]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            return text.Length<=16000?text:text[..16000]+"\n[запись сокращена]";
        }
    }
    internal void ConfigureFileLogging(bool enabled) {
        lock(_gate) {
            _writeFiles=enabled;
            while(_startup.TryDequeue(out var entry))if(enabled)AppendFile(entry);
        }
    }
    internal void ResolvePendingFileLogging() {
        lock(_gate)if(_writeFiles is null)ConfigureFileLogging(true);
    }
    internal void Failure(string message,Exception? error=null)=>Write("FATAL",message,error);
    internal void Write(string level,string message,Exception? error=null) {
        try {
            lock(_gate) {
                if(_writeFiles==false)return;
                string body=message+(error is null?"":"\n"+error);
                var entry=new LogEntry(DateTimeOffset.UtcNow,_stage,level,body);
                if(_writeFiles==true)AppendFile(entry);
                else {
                    if(_startup.Count>=32)_startup.Dequeue();
                    _startup.Enqueue(entry with {Body=Sanitize(body)});
                }
            }
        } catch(Exception) { /* Diagnostics cannot cause a second failure. */ }
    }
    private void AppendFile(LogEntry entry) {
        try {
            string body=Sanitize(entry.Body);
            byte[] bytes=Encoding.UTF8.GetBytes($"{entry.Time:O} pid={Environment.ProcessId} [{entry.Level}] stage={entry.Stage} {body}\r\n");
            var paths=(_logPath is null?Enumerable.Empty<string>():new[]{_logPath}).Concat(_directories.Select(d=>Path.Combine(d,_fileName))).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach(string path in paths)try {
                string directory=Path.GetDirectoryName(path)!;Directory.CreateDirectory(directory);
                if(File.Exists(path)&&new FileInfo(path).Length+bytes.Length>_maximumBytes)File.Move(path,path+".previous",true);
                using(var stream=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)) {stream.Write(bytes);stream.Flush(flushToDisk:true);}
                bool first=_logPath!=path;_logPath=path;
                if(first)Prune(directory,path);
                return;
            } catch(Exception) { /* Try the next independent local directory. */ }
        } catch(Exception) { }
    }
    private static void Prune(string directory,string current) {
        try {
            var files=new DirectoryInfo(directory).GetFiles("service-*.log*").OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
            for(int i=0;i<files.Length;i++)if(files[i].FullName!=current&&(i>=40||files[i].LastWriteTimeUtc<DateTime.UtcNow.AddDays(-14)))try{files[i].Delete();}catch(Exception) { }
        } catch(Exception) { }
    }
    public ILogger CreateLogger(string categoryName)=>new FileLogger(this,categoryName);
    private sealed class FileLogger(ServiceDiagnostics owner,string category) : ILogger {
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>owner.FileLoggingEnabled&&level>=LogLevel.Warning&&level!=LogLevel.None;
        public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter) {
            if(!IsEnabled(logLevel))return;
            try{owner.Write(logLevel.ToString(),category+": "+formatter(state,exception),exception);}catch(Exception) { }
        }
    }
    public void Dispose() {
        if(!_eventsAttached)return;_eventsAttached=false;
        AppDomain.CurrentDomain.UnhandledException-=Unhandled;
        AppDomain.CurrentDomain.ProcessExit-=Exiting;
        TaskScheduler.UnobservedTaskException-=Unobserved;
    }
}
