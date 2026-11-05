using System.Text;
using Opc.Ua;
using Opc.Ua.Client;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class OpcUaTransport : IPlcTransport,IOpcUaNodeAccess {
    private readonly PlcOptions _options;
    private readonly OpcUaClientOptions _clientOptions;
    private readonly OpcUaClientContext _context;
    private readonly OpcUaPlcProtocol _protocol;
    private OpcUaStructuredProtocol? _structuredProtocol;
    private readonly object _gate=new();
    private ISession? _session;
    private DiscoveryClient? _discovery;
    private Dictionary<OpcUaNodeAddress,NodeId> _nodeIds=[];
    private bool _aborted;

    public OpcUaTransport(PlcOptions options,OpcUaClientOptions clientOptions,OpcUaClientContext context) {
        options.ValidateOpcUa();_options=options;_clientOptions=clientOptions;_context=context;
        _protocol=new(options,this);
    }

    public async Task ConnectAsync(CancellationToken ct) {
        var endpointConfig=EndpointConfiguration.Create(_context.Configuration);
        endpointConfig.OperationTimeout=_options.ConnectTimeoutMs;
        using var discovery=await DiscoveryClient.CreateAsync(_context.Configuration,new Uri(_options.EndpointUrl),endpointConfig,ct:ct);
        lock(_gate) {
            if(_aborted)throw new OperationCanceledException("OPC UA transport aborted.",ct);
            _discovery=discovery;
        }
        EndpointDescription[] endpoints;
        try { endpoints=(await discovery.GetEndpointsAsync(null,ct)).ToArray(); }
        finally { lock(_gate)_discovery=null; }
        var selected=SelectEndpoint(endpoints,_options.EndpointUrl);
        // Use the configured host; the server certificate must contain this DNS name / IP in SAN.
        selected=(EndpointDescription)selected.Clone();
        selected.EndpointUrl=_options.EndpointUrl;
        var endpoint=new ConfiguredEndpoint(null,selected,endpointConfig);
        var session=await new DefaultSessionFactory(_context.Telemetry).CreateAsync(_context.Configuration,endpoint,
            updateBeforeConnect:false,checkDomain:true,sessionName:$"PackLabelling/{_options.Id}",
            sessionTimeout:(uint)_clientOptions.SessionTimeoutMs,identity:Identity(),preferredLocales:null,ct:ct);
        try {
            ct.ThrowIfCancellationRequested();
            session.OperationTimeout=_options.IoTimeoutMs;
            session.KeepAliveInterval=2000;
            var addresses=_options.CycleNodes().Select(n=>n.Node).Concat(_options.ServiceIo.AllNodes()).Distinct();
            var nodeIds=addresses.ToDictionary(a=>a,a=>ResolveNode(a,session.NamespaceUris));
            OpcUaStructuredProtocol? structured=null;
            if(_options.ExchangeMode=="StructuredUdt") {
                var codec=await OpcUaUdtModelReader.ReadAsync(session,_options.StructuredNodes,nodeIds,ct);
                structured=new(_options,this,codec);
            }
            lock(_gate) {
                if(_aborted)throw new OperationCanceledException("OPC UA transport aborted.",ct);
                _nodeIds=nodeIds;_session=session;_structuredProtocol=structured;
            }
            if(structured is not null)await structured.ValidateInitialValuesAsync(ct);
        } catch {
            lock(_gate) {if(ReferenceEquals(_session,session)){_session=null;_structuredProtocol=null;}}
            session.Dispose();throw;
        }
    }

    public static EndpointDescription SelectEndpoint(IEnumerable<EndpointDescription> endpoints,string url) {
        string path=new Uri(url).AbsolutePath;
        return endpoints.Where(e=>e.SecurityMode==MessageSecurityMode.SignAndEncrypt&&
            e.SecurityPolicyUri==SecurityPolicies.Basic256Sha256&&
            Uri.TryCreate(e.EndpointUrl,UriKind.Absolute,out var advertised)&&advertised.Scheme=="opc.tcp"&&advertised.AbsolutePath==path)
            .OrderByDescending(e=>e.SecurityLevel).FirstOrDefault()
            ??throw new IOException("OPC UA server does not advertise SignAndEncrypt / Basic256Sha256 for this endpoint.");
    }

    public static NodeId ResolveNode(OpcUaNodeAddress address,NamespaceTable namespaces) {
        int index=namespaces.GetIndex(address.NamespaceUri);
        if(index<0||index>ushort.MaxValue)throw new IOException($"OPC UA namespace not found: {address.NamespaceUri}.");
        var id=NodeId.Parse(address.Identifier);
        if(id.NamespaceIndex!=0||NodeId.IsNull(id))throw new ArgumentException("OPC UA Identifier must contain only s=/i=/g=/b=; configure NamespaceUri separately.");
        return new NodeId(id.Identifier,(ushort)index);
    }

    private IUserIdentity Identity() {
        if(_options.Authentication=="Anonymous")return new UserIdentity(new AnonymousIdentityToken());
        string user=Environment.GetEnvironmentVariable(_options.UserEnvironment!)??throw new InvalidOperationException($"Missing OPC UA user environment variable for {_options.Id}.");
        string password=Environment.GetEnvironmentVariable(_options.PasswordEnvironment!)??throw new InvalidOperationException($"Missing OPC UA password environment variable for {_options.Id}.");
        if(string.IsNullOrWhiteSpace(user)||password.Length==0)throw new InvalidOperationException($"Empty OPC UA credentials for {_options.Id}.");
        return new UserIdentity(user,Encoding.UTF8.GetBytes(password));
    }

    private (ISession Session,Dictionary<OpcUaNodeAddress,NodeId> Nodes) Connection() {
        lock(_gate)return (_session??throw new IOException("OPC UA session is not connected."),_nodeIds);
    }
    private OpcUaStructuredProtocol Structured() {
        lock(_gate)return _structuredProtocol??throw new InvalidOperationException("A connected StructuredUdt applicator is required.");
    }
    public Task<PlcFrame> ReadAsync(CancellationToken ct)=>_options.ExchangeMode=="StructuredUdt"?Structured().ReadAsync(ct):_protocol.ReadAsync(ct);
    public Task WriteAsync(PlcCommand command,CancellationToken ct)=>_options.ExchangeMode=="StructuredUdt"?Structured().WriteAsync(command,ct):_protocol.WriteAsync(command,ct);
    public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct)=>_options.ExchangeMode=="StructuredUdt"?Structured().SetServiceOutputAsync(name,active,ct):_protocol.SetServiceOutputAsync(name,active,ct);
    // Explicit APIs; ordinary startup and connection diagnostics never write HMI_SET.
    public Task<LabellerUdtValue> ReadLabellerSettingsAsync(CancellationToken ct)=>Structured().ReadSettingsAsync(ct);
    public Task<LabellerUdtValue> ReadLabellerDiagnosticsAsync(CancellationToken ct)=>Structured().ReadDiagnosticsAsync(ct);
    public Task<uint> WriteLabellerSettingsAsync(LabellerUdtValue value,uint expectedRevision,uint expectedRunEpoch,CancellationToken ct)
        =>Structured().WriteSettingsAsync(value,expectedRevision,expectedRunEpoch,ct);

    async Task<DataValue[]> IOpcUaNodeAccess.ReadAsync(IReadOnlyList<OpcUaNodeAddress> nodes,CancellationToken ct) {
        var(session,ids)=Connection();
        var request=new ReadValueIdCollection(nodes.Select(n=>new ReadValueId{NodeId=ids[n],AttributeId=Attributes.Value}));
        var response=await session.ReadAsync(null,0,TimestampsToReturn.Both,request,ct);
        return response.Results.ToArray();
    }
    async Task<StatusCode[]> IOpcUaNodeAccess.WriteAsync(IReadOnlyList<OpcUaWrite> values,CancellationToken ct) {
        var(session,ids)=Connection();
        var request=new WriteValueCollection(values.Select(v=>new WriteValue{NodeId=ids[v.Node],AttributeId=Attributes.Value,Value=new DataValue(new Variant(v.Value))}));
        var response=await session.WriteAsync(null,request,ct);
        return response.Results.ToArray();
    }

    public void Abort() {
        ISession? session;DiscoveryClient? discovery;
        lock(_gate) { _aborted=true;session=_session;_session=null;_structuredProtocol=null;discovery=_discovery;_discovery=null; }
        try { discovery?.Dispose(); } catch(Exception) { }
        try { session?.Dispose(); } catch(Exception) { }
    }
    public async ValueTask DisposeAsync() {
        ISession? session;DiscoveryClient? discovery;
        lock(_gate) { _aborted=true;session=_session;_session=null;_structuredProtocol=null;discovery=_discovery;_discovery=null; }
        discovery?.Dispose();
        if(session is null)return;
        try { using var timeout=new CancellationTokenSource(1000);await session.CloseAsync(1000,true,timeout.Token); }
        catch(Exception) { /* The worker will create a fresh session on its next connection. */ }
        finally { session.Dispose(); }
    }
}
