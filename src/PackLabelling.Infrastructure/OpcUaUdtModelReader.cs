using Opc.Ua;
using Opc.Ua.Client;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

internal static class OpcUaUdtModelReader {
    public static async Task<LabellerUdtCodec> ReadAsync(ISession session,LabellerUdtNodes nodes,
        IReadOnlyDictionary<OpcUaNodeAddress,NodeId> ids,CancellationToken ct) {
        (string Name,OpcUaNodeAddress Address)[] roots=[("HMI_SET",nodes.HmiSet),("HMI_CMD",nodes.HmiCmd),("HMI_STS",nodes.HmiSts),("HMI_DIAG",nodes.HmiDiag)];
        var attributes=new ReadValueIdCollection();
        foreach(var root in roots)foreach(uint attribute in new[]{Attributes.DataType,Attributes.ValueRank,Attributes.AccessLevel,Attributes.UserAccessLevel})
            attributes.Add(new(){NodeId=ids[root.Address],AttributeId=attribute});
        var rootValues=await ReadAsync(session,attributes,ct);
        var definitions=new ReadValueIdCollection();
        for(int i=0;i<roots.Length;i++) {
            var type=Typed<NodeId>(rootValues[4*i]);
            definitions.Add(new(){NodeId=type,AttributeId=Attributes.BrowseName});
            definitions.Add(new(){NodeId=type,AttributeId=Attributes.DataTypeDefinition});
        }
        var definitionValues=await ReadAsync(session,definitions,ct);
        var bindings=new List<LabellerUdtBinding>();
        for(int i=0;i<roots.Length;i++) {
            StructureDefinition definition=definitionValues[2*i+1].Value switch {
                ExtensionObject {Body:StructureDefinition d}=>d,
                StructureDefinition d=>d,
                _=>throw new InvalidDataException("PLC must expose DataTypeDefinition for the labeller UDTs; no guessed encoding is allowed.")
            };
            bindings.Add(LabellerUdtCodec.ValidateDefinition(roots[i].Name,Typed<NodeId>(rootValues[4*i]),
                Typed<QualifiedName>(definitionValues[2*i]),definition,session.NamespaceUris,
                Typed<int>(rootValues[4*i+1]),Typed<byte>(rootValues[4*i+2]),Typed<byte>(rootValues[4*i+3])));
        }
        // Revision aliases must remain scalar UInt32. Their equality with UDT members is checked on every snapshot.
        var revisions=new ReadValueIdCollection(new[]{nodes.SetRevision,nodes.CommandRevision,nodes.StatusReadRevision,nodes.DiagReadRevision}
            .Select(n=>new ReadValueId{NodeId=ids[n],AttributeId=Attributes.DataType}));
        if((await ReadAsync(session,revisions,ct)).Any(v=>Typed<NodeId>(v)!=DataTypeIds.UInt32))
            throw new InvalidDataException("UDT revision aliases must have DataType UInt32.");
        return new(session.NamespaceUris,bindings);
    }
    private static async Task<DataValue[]> ReadAsync(ISession session,ReadValueIdCollection request,CancellationToken ct) {
        var response=await session.ReadAsync(null,0,TimestampsToReturn.Neither,request,ct);
        if(response.Results.Count!=request.Count||response.Results.Any(v=>!StatusCode.IsGood(v.StatusCode)))
            throw new IOException("UDT metadata is unavailable or has bad/uncertain quality.");
        return response.Results.ToArray();
    }
    private static T Typed<T>(DataValue v)=>v.Value is T value?value:throw new InvalidDataException("Unexpected UDT metadata type: "+typeof(T).Name);
}
