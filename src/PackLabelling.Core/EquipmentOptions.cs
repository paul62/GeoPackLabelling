using System.Globalization;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class EquipmentOptions {
    public bool Simulation { get; set; }
    public string PipeName { get; set; } = "PackLabelling.Equipment";
    public string? OperatorGroup { get; set; }
    public string ConnectionString { get; set; } = "";
    public string LocalSqlConnectionString { get; set; } = "";
    public string StationId { get; set; } = "REPLACE_WITH_UNIQUE_PC_ID";
    public int LineNumber {get;set;}
    public int SyncPollMs { get; set; } = 2000;
    public int SyncBatchSize { get; set; } = 100;
    public int RemoteOperationTimeoutMs { get; set; } = 10000;
    public int CacheRefreshMs { get; set; } = 15000;
    public int CacheMaxAgeHours { get; set; } = 48;
    public int CacheUnitLimitPerProduct { get; set; } = 10000;
    public List<string> OfflineProductCodes { get; set; } = [];
    public string InitialProductCode { get; set; } = "";
    public string TemplatesDirectory { get; set; } = "Templates";
    public Dictionary<string,string> MxlProfiles {get;set;}=[];
    public Dictionary<string,string> MxlDataProfiles {get;set;}=[];
    public Dictionary<string,string> MxlTemplateProfiles {get;set;}=[];
    public Dictionary<string,int> MxlTemplateBlowAfterSensorMs {get;set;}=[];
    public bool ReadLabelFields { get; set; }
    public ErpArticleOptions ErpArticles {get;set;}=new();
    public LogisticsCodeOptions Logistics {get;set;}=new();
    public DeviceAvailabilityOptions Availability {get;set;}=new();
    public BatchPolicyOptions BatchPolicy {get;set;}=new();
    public int PrintedTimeoutMs { get; set; } = 20000;
    public int PrepareAckTimeoutMs {get;set;}=3000;
    public int ApplyRequestTimeoutMs {get;set;}=120000;
    public ApplicatorParameters ApplicatorCycle {get;set;}=new();
    public int ApplyTimeoutMs { get; set; } = 15000;
    public List<PlcOptions> Plcs { get; set; } = [];
    public List<MarkerOptions> Markers { get; set; } = [];

    public void Validate()=>Validate(false);
    public void Validate(bool allowUnconfiguredDevices) {
        if(LineNumber is <0 or >999999)throw new ArgumentException("Номер линии должен быть от 1 до 999999; 0 означает, что номер ещё не задан.");
        ApplicatorCycle.Validate();
        ErpArticles.OfflineQr.Validate();
        Logistics.Validate();
        Availability.Validate();
        BatchPolicy.Validate();
        foreach(var p in Plcs)DeviceAvailabilityOptions.ValidateOverride(p.AvailabilityMode);
        foreach(var m in Markers)DeviceAvailabilityOptions.ValidateOverride(m.AvailabilityMode);
        if(PrepareAckTimeoutMs is <100 or >30000 || ApplyRequestTimeoutMs is <100 or >3600000)throw new ArgumentException("Некорректные тайм-ауты подготовки/запроса нанесения.");
        if(ErpArticles.QrPattern.Length>2048 || ErpArticles.UnitBindings.Count>2 || ErpArticles.Templates.Count>1000)
            throw new ArgumentException("ERP article configuration is too large.");
        if(Plcs.Count>16)throw new ArgumentException("At most 16 PLC connections supported.");
        if(string.IsNullOrWhiteSpace(PipeName)||PipeName.Length>100||PipeName.Contains('\\'))throw new ArgumentException("Invalid pipe name.");
        if (Plcs.Select(p => p.Id).Distinct().Count() != Plcs.Count) throw new ArgumentException("Duplicate PLC id.");
        if (Markers.Count != 3 || Markers.Select(m => m.Id).Distinct().Count() != 3 || Markers.Any(m=>!Enum.IsDefined(m.Id))) throw new ArgumentException("Exactly three valid markers required.");
        foreach (var m in Markers) {
            var plc=Plcs.SingleOrDefault(p=>p.Id==m.ApplicatorPlcId)??throw new ArgumentException($"Unknown applicator PLC: {m.ApplicatorPlcId}");
            var expected=m.Id==MarkerId.Roll?PlcRole.RollApplicator:m.Id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator;
            if(plc.Role!=expected)throw new ArgumentException($"Wrong PLC role for marker {m.Id}.");
        }
        if (Plcs.Count(p => p.Role == PlcRole.RollLine) != 1 || Plcs.Count(p => p.Role == PlcRole.PalletLine) != 1)
            throw new ArgumentException("One roll line PLC and one pallet line PLC required.");
        if (PrintedTimeoutMs < 100 || ApplyTimeoutMs < 100) throw new ArgumentException("Invalid handshake timeout.");
        foreach (var p in Plcs) {
            if(!Enum.IsDefined(p.Role)||string.IsNullOrWhiteSpace(p.Id))throw new ArgumentException("Invalid PLC id/role.");
            p.ValidateTiming();
            p.S7.ReadCpuModeCodes();
            if (!Simulation && (!allowUnconfiguredDevices || !string.IsNullOrWhiteSpace(p.EndpointUrl))) p.ValidateConnection();
        }
        if (!Simulation && ErpArticles.Enabled && string.IsNullOrWhiteSpace(ConnectionString)) throw new ArgumentException("Для включённой ERP задайте подключение к удалённой SQL Server.");
        if (!Simulation && string.IsNullOrWhiteSpace(LocalSqlConnectionString)) throw new ArgumentException("Local SQL Server Express connection string required.");
        if(!Simulation || !string.IsNullOrWhiteSpace(LocalSqlConnectionString))ValidateStationIdentity();
        if(SyncPollMs<500||SyncBatchSize is < 1 or > 1000||RemoteOperationTimeoutMs<1000||CacheRefreshMs<1000||
            CacheMaxAgeHours is < 1 or > 8760||CacheUnitLimitPerProduct is < 1 or > 100000||OfflineProductCodes.Count>32)
            throw new ArgumentException("Invalid database synchronization/cache settings.");
        if(!Simulation && Plcs.Where(p=>!string.IsNullOrWhiteSpace(p.EndpointUrl)).GroupBy(p=>new Uri(p.EndpointUrl).Host,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            throw new ArgumentException("A physical PLC must have one connection worker; adapt multiple areas instead of duplicating its endpoint.");
        if(!Simulation && Markers.Where(m=>m.Transport!="WindowsDriver"&&!string.IsNullOrWhiteSpace(m.Host)).GroupBy(m=>m.Host.ToUpperInvariant()).Any(g=>g.Count()>1))
            throw new ArgumentException("A physical network printer must have one serial queue.");
        if(!Simulation && Markers.Where(m=>m.Transport=="WindowsDriver").GroupBy(m=>m.WindowsPrinterName,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            throw new ArgumentException("One Windows printer queue cannot be shared by multiple marker workers.");
        foreach (var m in Markers) {
            if(m.MaxPrintAttempts is <1 or >5 || m.PrintRetryDelayMs is <100 or >30000)throw new ArgumentException("Некорректное число попыток печати или задержка повтора.");
            if(m.SendTimeoutMs is <100 or >120000)throw new ArgumentException("Invalid printer timeout.");
            if(m.Transport=="WindowsDriver") {
                if(string.IsNullOrWhiteSpace(m.WindowsPrinterName)||m.WindowsPrinterName.Length>256||
                    m.WindowsPrinterName.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)||
                    m.WindowsDpi is not (203 or 300 or 406))
                    throw new ArgumentException("Для WindowsDriver задайте очередь WindowsPrinterName и её DPI (203/300/406).");
            } else if(m.Port<1||m.Port>65535)throw new ArgumentException("Invalid printer port.");
            if (!Simulation && ((m.Transport!="WindowsDriver" && ((!allowUnconfiguredDevices&&string.IsNullOrWhiteSpace(m.Host))||m.Host.Contains("REPLACE"))) || (string.IsNullOrWhiteSpace(m.TemplateFile)&&ErpArticles.Templates.Count==0)))
                throw new ArgumentException($"Configure printer and template for {m.Id}.");
            if (!Simulation && m.Transport == "Ftp" && (string.IsNullOrWhiteSpace(m.RemotePath) || m.RemotePath.Contains("REPLACE") || string.IsNullOrWhiteSpace(m.UserEnvironment) || string.IsNullOrWhiteSpace(m.PasswordEnvironment)))
                throw new ArgumentException($"Configure FTP path and credential environment names for {m.Id}.");
            if (m.Transport is not ("Ftp" or "Tcp" or "WindowsDriver")) throw new ArgumentException("Transport must be Ftp, Tcp or WindowsDriver.");
            if(m.Transport=="WindowsDriver"&&!string.IsNullOrWhiteSpace(m.TemplateFile)&&!Path.GetExtension(m.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Для печати через драйвер Windows требуется .mxl макет.");
            if(!Simulation && Path.GetExtension(m.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(m.MxlProfileFile))
                throw new ArgumentException("Configure MxlProfileFile for "+m.Id+".");
        }
    }
    public void ValidateStationIdentity() {
        if(StationId.Length is <1 or >64 || StationId.Any(c=>!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.')))
            throw new ArgumentException("StationId must be a permanent unique lowercase PC id (1..64 letters/digits/._-).");
    }
}
public sealed class PlcOptions {
    public string Id { get; set; } = "";
    public PlcRole Role { get; set; }
    public string EndpointUrl { get; set; } = "";
    public string Protocol {get;set;}="S7";
    public string AvailabilityMode {get;set;}="Default";
    public S7ConnectionOptions S7 {get;set;}=new();
    public int PollMs { get; set; } = 100;
    public int IoTimeoutMs { get; set; } = 3000;
    public int ConnectTimeoutMs { get; set; } = 15000;
    public int SnapshotAttempts { get; set; } = 3;
    public int HeartbeatTimeoutMs { get; set; } = 3000;
    public string SequenceEpoch { get; set; } = "commissioning-1";
    public string NumberFormat { get; set; } = "D6";

    public void ValidateTiming() {
        if(PollMs<50 || IoTimeoutMs<100 || ConnectTimeoutMs<1000 || SnapshotAttempts is < 1 or > 10 ||
            string.IsNullOrWhiteSpace(SequenceEpoch) || HeartbeatTimeoutMs is < 500 or > 60000 ||
            PollMs>HeartbeatTimeoutMs/3 || IoTimeoutMs>HeartbeatTimeoutMs)
            throw new ArgumentException("Invalid PLC timing/epoch: heartbeat timeout must allow three polls and cover the I/O timeout.");
    }

    public void ValidateConnection() {
        if(Protocol=="S7") {
            ValidateTiming();
            if(!Uri.TryCreate(EndpointUrl,UriKind.Absolute,out var url)||url.Scheme!="s7"||url.Port is <1 or >65535||
                url.UserInfo.Length!=0||url.Query.Length!=0||url.Fragment.Length!=0||url.AbsolutePath is not ("" or "/")||
                !System.Net.IPAddress.TryParse(url.Host.Trim('[',']'),out var address)||
                address.Equals(System.Net.IPAddress.Any)||address.Equals(System.Net.IPAddress.IPv6Any)||
                S7.Cpu is not ("S71200" or "S71500")||S7.Rack is <0 or >7||S7.Slot is <0 or >31||S7.DbNumber is <1 or >65535||
                (S7.PalletSide2DbNumber is {} second && (Role!=PlcRole.PalletLine||second is <1 or >65535||second==S7.DbNumber)))
                throw new ArgumentException("Configure S7 numeric endpoint s7://IP:102, CPU, rack/slot and standard DB number.");
        } else throw new ArgumentException("Поддерживается только Protocol=S7.");
    }
}
public sealed class S7ConnectionOptions {
    public string Cpu {get;set;}="S71200";
    public short Rack {get;set;}
    public short Slot {get;set;}
    public int DbNumber {get;set;}=100;
    public int? PalletSide2DbNumber {get;set;}
    public string CpuRunCodes {get;set;}="0x08";
    public string CpuStopCodes {get;set;}="0x03, 0x04";
    public string CpuStartupCodes {get;set;}="";

    public (HashSet<byte> Run,HashSet<byte> Stop,HashSet<byte> Startup) ReadCpuModeCodes() {
        var run=ParseCodes(CpuRunCodes,"RUN");
        var stop=ParseCodes(CpuStopCodes,"STOP");
        HashSet<byte> startup=string.IsNullOrWhiteSpace(CpuStartupCodes)?[]:ParseCodes(CpuStartupCodes,"STARTUP");
        if(run.Overlaps(stop)||startup.Overlaps(run)||startup.Overlaps(stop))
            throw new ArgumentException("Один код ЦПУ может соответствовать только одному режиму.");
        return (run,stop,startup);
    }
    private static HashSet<byte> ParseCodes(string? value,string mode) {
        var result=new HashSet<byte>();
        if(string.IsNullOrWhiteSpace(value)||value.Length>1536)
            throw new ArgumentException($"Укажите коды ЦПУ для {mode} через запятую.");
        foreach(string token in value.Split(',',StringSplitOptions.TrimEntries)) {
            bool hexadecimal=token.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
            if(!byte.TryParse(hexadecimal?token.AsSpan(2):token.AsSpan(),hexadecimal?NumberStyles.AllowHexSpecifier:NumberStyles.None,
                CultureInfo.InvariantCulture,out byte code)||!result.Add(code))
                throw new ArgumentException($"Коды ЦПУ для {mode} должны быть разными числами от 0 до 255 (или 0x00–0xFF).");
        }
        return result;
    }
}

public sealed class MarkerOptions {
    public MarkerId Id { get; set; }
    public string ApplicatorPlcId { get; set; } = "";
    public string Host { get; set; } = "";
    public string Transport { get; set; } = "Ftp";
    public string AvailabilityMode {get;set;}="Default";
    public string WindowsPrinterName { get; set; } = "";
    public int WindowsDpi { get; set; } = 300;
    public int Port { get; set; } = 21;
    public string? RemotePath { get; set; }
    public string? UserEnvironment { get; set; }
    public string? PasswordEnvironment { get; set; }
    public string TemplateFile { get; set; } = "";
    public string MxlProfileFile { get; set; } = "";
    public string Encoding { get; set; } = "utf-8";
    public int SendTimeoutMs { get; set; } = 8000;
    public int MaxPrintAttempts {get;set;}=1;
    public int PrintRetryDelayMs {get;set;}=1000;
}


