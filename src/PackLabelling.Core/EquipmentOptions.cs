using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class EquipmentOptions {
    public bool Simulation { get; set; } = true;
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
    public string InitialProductCode { get; set; } = "100241";
    public string TemplatesDirectory { get; set; } = "Templates";
    public bool ReadLabelFields { get; set; }
    public ErpArticleOptions ErpArticles {get;set;}=new();
    public int PrintedTimeoutMs { get; set; } = 20000;
    public int PrepareAckTimeoutMs {get;set;}=3000;
    public int ApplyRequestTimeoutMs {get;set;}=120000;
    public ApplicatorParameters ApplicatorCycle {get;set;}=new();
    public int ApplyTimeoutMs { get; set; } = 15000;
    public OpcUaClientOptions OpcUa { get; set; } = new();
    public List<PlcOptions> Plcs { get; set; } = [];
    public List<MarkerOptions> Markers { get; set; } = [];

    public void Validate() {
        if(LineNumber is <0 or >999999)throw new ArgumentException("Номер линии должен быть от 1 до 999999; 0 означает, что номер ещё не задан.");
        ApplicatorCycle.Validate();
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
            if (!Simulation) p.ValidateConnection();
        }
        if (!Simulation && string.IsNullOrWhiteSpace(ConnectionString)) throw new ArgumentException("SQL connection string required.");
        if (!Simulation && string.IsNullOrWhiteSpace(LocalSqlConnectionString)) throw new ArgumentException("Local SQL Server Express connection string required.");
        if(!Simulation || !string.IsNullOrWhiteSpace(LocalSqlConnectionString))ValidateStationIdentity();
        if(SyncPollMs<500||SyncBatchSize is < 1 or > 1000||RemoteOperationTimeoutMs<1000||CacheRefreshMs<1000||
            CacheMaxAgeHours is < 1 or > 8760||CacheUnitLimitPerProduct is < 1 or > 100000||OfflineProductCodes.Count>32)
            throw new ArgumentException("Invalid database synchronization/cache settings.");
        if (!Simulation&&Plcs.Any(p=>p.Protocol=="OpcUa")) OpcUa.Validate();
        if(!Simulation && Plcs.GroupBy(p=>new Uri(p.EndpointUrl).Authority,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            throw new ArgumentException("A physical OPC UA server must have one connection worker; adapt multiple areas instead of duplicating its endpoint.");
        if(!Simulation && Markers.Where(m=>m.Transport!="WindowsDriver").GroupBy(m=>m.Host.ToUpperInvariant()).Any(g=>g.Count()>1))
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
            if (!Simulation && ((m.Transport!="WindowsDriver" && (string.IsNullOrWhiteSpace(m.Host)||m.Host.Contains("REPLACE"))) || string.IsNullOrWhiteSpace(m.TemplateFile)))
                throw new ArgumentException($"Configure printer and template for {m.Id}.");
            if (!Simulation && m.Transport == "Ftp" && (string.IsNullOrWhiteSpace(m.RemotePath) || m.RemotePath.Contains("REPLACE") || string.IsNullOrWhiteSpace(m.UserEnvironment) || string.IsNullOrWhiteSpace(m.PasswordEnvironment)))
                throw new ArgumentException($"Configure FTP path and credential environment names for {m.Id}.");
            if (m.Transport is not ("Ftp" or "Tcp" or "WindowsDriver")) throw new ArgumentException("Transport must be Ftp, Tcp or WindowsDriver.");
            if(m.Transport=="WindowsDriver"&&!Path.GetExtension(m.TemplateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase))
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
    public string Protocol {get;set;}="OpcUa";
    public S7ConnectionOptions S7 {get;set;}=new();
    public string Authentication { get; set; } = "UserName";
    public string? UserEnvironment { get; set; }
    public string? PasswordEnvironment { get; set; }
    public OpcUaNodes Nodes { get; set; } = new();
    // Opt in per applicator. Line PLCs and FW4.4 keep the existing scalar contract.
    public string ExchangeMode {get;set;}="Scalar";
    public LabellerUdtNodes StructuredNodes {get;set;}=new();
    public PlcServiceIoOptions ServiceIo {get;set;}=new();
    public int PollMs { get; set; } = 200;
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

    public void ValidateOpcUa() {
        ValidateTiming();
        if(!Uri.TryCreate(EndpointUrl,UriKind.Absolute,out var endpoint)||endpoint.Scheme!="opc.tcp"||
            string.IsNullOrWhiteSpace(endpoint.Host)||endpoint.Port is < 1 or > 65535||
            endpoint.UserInfo.Length!=0||endpoint.Query.Length!=0||endpoint.Fragment.Length!=0||
            EndpointUrl.Contains("REPLACE",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Configure opc.tcp endpoint with an explicit port for PLC {Id}.");
        if(Authentication is not ("UserName" or "Anonymous"))throw new ArgumentException("OPC UA authentication must be UserName or Anonymous.");
        if(Authentication=="UserName"&&(string.IsNullOrWhiteSpace(UserEnvironment)||string.IsNullOrWhiteSpace(PasswordEnvironment)))
            throw new ArgumentException($"Configure credential environment names for PLC {Id}.");
        if(ExchangeMode is not ("Scalar" or "StructuredUdt"))throw new ArgumentException("ExchangeMode must be Scalar or StructuredUdt.");
        if(ExchangeMode=="StructuredUdt" && Role is PlcRole.RollLine or PlcRole.PalletLine)
            throw new ArgumentException("StructuredUdt is the labeller contract, not the line PLC contract.");
        var nodes=CycleNodes().ToArray();
        foreach(var(name,node) in nodes) {
            if(string.IsNullOrWhiteSpace(node.NamespaceUri)||string.IsNullOrWhiteSpace(node.Identifier)||
                node.NamespaceUri.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)||node.Identifier.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)||
                !(node.Identifier.StartsWith("s=")||node.Identifier.StartsWith("i=")||node.Identifier.StartsWith("g=")||node.Identifier.StartsWith("b=")))
                throw new ArgumentException($"Configure NamespaceUri and identifier (s=/i=/g=/b=) for {Id}/{name}.");
        }
        if(nodes.Select(n=>n.Node).Distinct().Count()!=nodes.Length)throw new ArgumentException($"OPC UA status/command nodes overlap: {Id}.");
        ServiceIo.Validate(Id,nodes.Select(n=>n.Node).ToHashSet());
    }
    public void ValidateConnection() {
        if(Protocol=="OpcUa")ValidateOpcUa();
        else if(Protocol=="S7") {
            ValidateTiming();
            if(!Uri.TryCreate(EndpointUrl,UriKind.Absolute,out var url)||url.Scheme!="s7"||url.Port is <1 or >65535||
                url.UserInfo.Length!=0||url.Query.Length!=0||url.Fragment.Length!=0||url.AbsolutePath is not ("" or "/")||
                !System.Net.IPAddress.TryParse(url.Host.Trim('[',']'),out var address)||
                address.Equals(System.Net.IPAddress.Any)||address.Equals(System.Net.IPAddress.IPv6Any)||
                S7.Cpu is not ("S71200" or "S71500")||S7.Rack is <0 or >7||S7.Slot is <0 or >31||S7.DbNumber is <1 or >65535)
                throw new ArgumentException("Configure S7 numeric endpoint s7://IP:102, CPU, rack/slot and standard DB number.");
        } else throw new ArgumentException("PLC Protocol must be S7 or OpcUa.");
    }
    public IEnumerable<(string Name,OpcUaNodeAddress Node)> CycleNodes()=>ExchangeMode=="StructuredUdt"?StructuredNodes.All():Nodes.All();
}
public sealed class S7ConnectionOptions {
    public string Cpu {get;set;}="S71200";
    public short Rack {get;set;}
    public short Slot {get;set;}
    public int DbNumber {get;set;}=100;
}

public sealed class LabellerUdtNodes {
    public OpcUaNodeAddress HmiSet {get;set;}=new();
    public OpcUaNodeAddress HmiCmd {get;set;}=new();
    public OpcUaNodeAddress HmiSts {get;set;}=new();
    public OpcUaNodeAddress HmiDiag {get;set;}=new();
    public OpcUaNodeAddress SetRevision {get;set;}=new();
    public OpcUaNodeAddress CommandRevision {get;set;}=new();
    public OpcUaNodeAddress StatusReadRevision {get;set;}=new();
    public OpcUaNodeAddress DiagReadRevision {get;set;}=new();
    public IEnumerable<(string Name,OpcUaNodeAddress Node)> All() {
        yield return(nameof(HmiSet),HmiSet);yield return(nameof(HmiCmd),HmiCmd);
        yield return(nameof(HmiSts),HmiSts);yield return(nameof(HmiDiag),HmiDiag);
        yield return(nameof(SetRevision),SetRevision);yield return(nameof(CommandRevision),CommandRevision);
        yield return(nameof(StatusReadRevision),StatusReadRevision);yield return(nameof(DiagReadRevision),DiagReadRevision);
    }
}

// Service writes target PLC-owned command variables, never raw process outputs.
public sealed class PlcServiceIoOptions {
    public OpcUaNodeAddress? ServiceModeNode {get;set;}
    public List<PlcServiceInput> Inputs {get;set;}=[];
    public List<PlcServiceOutput> Outputs {get;set;}=[];
    public IEnumerable<OpcUaNodeAddress> AllNodes() {
        if(ServiceModeNode is not null)yield return ServiceModeNode;
        foreach(var input in Inputs)yield return input.Node;
        foreach(var output in Outputs){yield return output.ReadbackNode;yield return output.CommandNode;}
    }
    public void Validate(string plcId,HashSet<OpcUaNodeAddress> cycleNodes) {
        if(Inputs.Count>64||Outputs.Count>32)throw new ArgumentException("Слишком много сервисных входов/выходов: "+plcId);
        var names=Inputs.Select(x=>x.Name).Concat(Outputs.Select(x=>x.Name)).ToArray();
        if(names.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>64)||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)
            throw new ArgumentException("Повторяющиеся или некорректные имена сервисных сигналов: "+plcId);
        if(Outputs.Count>0&&ServiceModeNode is null)throw new ArgumentException("Сервисные выходы требуют подтверждения сервисного режима ПЛК: "+plcId);
        foreach(var addr in AllNodes())if(string.IsNullOrWhiteSpace(addr.NamespaceUri)||addr.NamespaceUri.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)||
            string.IsNullOrWhiteSpace(addr.Identifier)||addr.Identifier.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)||
            !(addr.Identifier.StartsWith("s=")||addr.Identifier.StartsWith("i=")||addr.Identifier.StartsWith("g=")||addr.Identifier.StartsWith("b=")))
                throw new ArgumentException("Настройте OPC UA адрес сервисного сигнала: "+plcId);
        var commandNodes=Outputs.Select(x=>x.CommandNode).ToArray();
        if(commandNodes.Distinct().Count()!=commandNodes.Length||commandNodes.Any(x=>cycleNodes.Contains(x)||
            x==ServiceModeNode||Inputs.Any(i=>i.Node==x)||Outputs.Any(o=>o.ReadbackNode==x)))
            throw new ArgumentException("Сервисные команды должны иметь отдельные PLC NodeId: "+plcId);
    }
}
public sealed class PlcServiceInput {
    public string Name {get;set;}="";
    public OpcUaNodeAddress Node {get;set;}=new();
}
public sealed class PlcServiceOutput {
    public string Name {get;set;}="";
    public OpcUaNodeAddress ReadbackNode {get;set;}=new();
    public OpcUaNodeAddress CommandNode {get;set;}=new();
}

public sealed class OpcUaClientOptions {
    public string PkiDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"PackLabelling","OpcUa","pki");
    public string ApplicationUri { get; set; } = "";
    public int SessionTimeoutMs { get; set; } = 60000;
    public void Validate() {
        if(string.IsNullOrWhiteSpace(PkiDirectory)||SessionTimeoutMs<10000)throw new ArgumentException("Invalid OPC UA PKI/session configuration.");
        if(ApplicationUri.Length!=0&&(!Uri.TryCreate(ApplicationUri,UriKind.Absolute,out _)||ApplicationUri.Contains("REPLACE",StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Invalid OPC UA application URI.");
    }
}

// Namespace indexes may change after a PLC download. Resolve the URI on each new session.
public sealed record OpcUaNodeAddress {
    public string NamespaceUri { get; init; } = "";
    public string Identifier { get; init; } = "";
}
public sealed class OpcUaNodes {
    public OpcUaNodeAddress CommandContractToken {get;set;}=new();
    public OpcUaNodeAddress ProductCode {get;set;}=new();
    public OpcUaNodeAddress ApplyRequest {get;set;}=new();
    public OpcUaNodeAddress ApplyRequestSequence {get;set;}=new();
    public OpcUaNodeAddress PrintPermitSequence {get;set;}=new();
    public OpcUaNodeAddress CycleState {get;set;}=new();
    public OpcUaNodeAddress FaultCode {get;set;}=new();
    public OpcUaNodeAddress HomePosition {get;set;}=new();
    public OpcUaNodeAddress PadContact {get;set;}=new();
    public OpcUaNodeAddress LowerPosition {get;set;}=new();
    public OpcUaNodeAddress PrintFinished {get;set;}=new();
    public OpcUaNodeAddress LabelPresent {get;set;}=new();
    public OpcUaNodeAddress ContractVersion {get;set;}=new();
    public OpcUaNodeAddress ProgramRunning { get; set; } = new();
    public OpcUaNodeAddress Heartbeat { get; set; } = new();
    public OpcUaNodeAddress RunEpoch { get; set; } = new();
    public OpcUaNodeAddress ReadRevision { get; set; } = new();
    public OpcUaNodeAddress RequestSequence { get; set; } = new();
    public OpcUaNodeAddress Request { get; set; } = new();
    public OpcUaNodeAddress Ready { get; set; } = new();
    public OpcUaNodeAddress LabelReady { get; set; } = new();
    public OpcUaNodeAddress Fault { get; set; } = new();
    public OpcUaNodeAddress UnitNumber { get; set; } = new();
    public OpcUaNodeAddress PrintedSequence { get; set; } = new();
    public OpcUaNodeAddress AppliedSequence { get; set; } = new();
    public OpcUaNodeAddress CommandRevision { get; set; } = new();
    public OpcUaNodeAddress JobSequence { get; set; } = new();
    public OpcUaNodeAddress CommandCode { get; set; } = new();
    public OpcUaNodeAddress CommandRequestSequence { get; set; } = new();
    public OpcUaNodeAddress CommandRunEpoch { get; set; } = new();

    public IEnumerable<(string Name,OpcUaNodeAddress Node)> All() {
        yield return(nameof(CommandContractToken),CommandContractToken);
        yield return(nameof(ProductCode),ProductCode);
        yield return(nameof(ApplyRequest),ApplyRequest);
        yield return(nameof(ApplyRequestSequence),ApplyRequestSequence);
        yield return(nameof(PrintPermitSequence),PrintPermitSequence);
        yield return(nameof(CycleState),CycleState);
        yield return(nameof(FaultCode),FaultCode);
        yield return(nameof(HomePosition),HomePosition);
        yield return(nameof(PadContact),PadContact);
        yield return(nameof(LowerPosition),LowerPosition);
        yield return(nameof(PrintFinished),PrintFinished);
        yield return(nameof(LabelPresent),LabelPresent);
        yield return(nameof(ContractVersion),ContractVersion);
        yield return(nameof(ProgramRunning),ProgramRunning);yield return(nameof(Heartbeat),Heartbeat);yield return(nameof(RunEpoch),RunEpoch);
        yield return(nameof(ReadRevision),ReadRevision);yield return(nameof(RequestSequence),RequestSequence);
        yield return(nameof(Request),Request);yield return(nameof(Ready),Ready);yield return(nameof(LabelReady),LabelReady);
        yield return(nameof(Fault),Fault);yield return(nameof(UnitNumber),UnitNumber);
        yield return(nameof(PrintedSequence),PrintedSequence);yield return(nameof(AppliedSequence),AppliedSequence);
        yield return(nameof(CommandRevision),CommandRevision);yield return(nameof(JobSequence),JobSequence);
        yield return(nameof(CommandCode),CommandCode);yield return(nameof(CommandRequestSequence),CommandRequestSequence);
        yield return(nameof(CommandRunEpoch),CommandRunEpoch);
    }
}
public sealed class MarkerOptions {
    public MarkerId Id { get; set; }
    public string ApplicatorPlcId { get; set; } = "";
    public string Host { get; set; } = "";
    public string Transport { get; set; } = "Ftp";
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


