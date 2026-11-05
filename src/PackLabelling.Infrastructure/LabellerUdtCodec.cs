using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Opc.Ua;

namespace PackLabelling.Infrastructure;

// Only the four versioned labeller structures are accepted. This is not an arbitrary UA type loader.
public sealed class LabellerUdtValue {
    public string Name {get;}
    public IReadOnlyDictionary<string,object> Fields {get;}
    public LabellerUdtValue(string name,IReadOnlyDictionary<string,object> fields) {
        Name=name;Fields=new ReadOnlyDictionary<string,object>(new Dictionary<string,object>(fields,StringComparer.Ordinal));
    }
    public T Get<T>(string name)=>Fields.TryGetValue(name,out var value)&&value is T typed?typed:
        throw new InvalidDataException($"{Name}.{name}: expected {typeof(T).Name}.");
    public LabellerUdtValue With(params (string Name,object Value)[] changes) {
        var fields=new Dictionary<string,object>(Fields,StringComparer.Ordinal);
        foreach(var change in changes)fields[change.Name]=change.Value;
        return new(Name,fields);
    }
}

public sealed record LabellerUdtBinding(string Name,NodeId DataTypeId,NodeId BinaryEncodingId);

public sealed class LabellerUdtCodec {
    public const string ModelNamespaceUri="urn:packlabelling:labeller:udt:1";
    private sealed record Field(string Name,string UaType);
    private sealed record Structure(string Name,string PlcType,Field[] Fields);
    private static readonly IReadOnlyDictionary<string,Structure> Schema=LoadSchema();
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly NamespaceTable _namespaces;
    private readonly IReadOnlyDictionary<string,LabellerUdtBinding> _bindings;
    public static IEnumerable<string> Names=>Schema.Keys;

    public LabellerUdtCodec(NamespaceTable namespaces,IEnumerable<LabellerUdtBinding> bindings) {
        _namespaces=namespaces;
        _bindings=bindings.ToDictionary(x=>x.Name,StringComparer.Ordinal);
        if(_bindings.Count!=4||Schema.Keys.Any(x=>!_bindings.ContainsKey(x))||
            _bindings.Values.Select(x=>x.DataTypeId).Distinct().Count()!=4||_bindings.Values.Select(x=>x.BinaryEncodingId).Distinct().Count()!=4)
            throw new InvalidDataException("Four distinct labeller UDT types and binary encodings are required.");
    }
    private static IReadOnlyDictionary<string,Structure> LoadSchema() {
        using var stream=typeof(LabellerUdtCodec).Assembly.GetManifestResourceStream("PackLabelling.LabellerUdtContract.json")
            ??throw new InvalidDataException("Missing embedded labeller UDT contract.");
        using var json=JsonDocument.Parse(stream);
        if(json.RootElement.GetProperty("Version").GetString()!="1.0.0"||json.RootElement.GetProperty("NamespaceUri").GetString()!=ModelNamespaceUri)
            throw new InvalidDataException("Unsupported labeller model version.");
        return json.RootElement.GetProperty("Structures").EnumerateArray().Select(x=>new Structure(
            x.GetProperty("Name").GetString()!,x.GetProperty("PlcType").GetString()!,
            x.GetProperty("Fields").EnumerateArray().Select(f=>new Field(f.GetProperty("Name").GetString()!,f.GetProperty("UaType").GetString()!)).ToArray()))
            .ToDictionary(x=>x.Name,StringComparer.Ordinal);
    }
    public static LabellerUdtBinding ValidateDefinition(string name,NodeId dataType,QualifiedName browseName,
        StructureDefinition definition,NamespaceTable namespaces,int valueRank,byte accessLevel,byte userAccessLevel) {
        var schema=Schema[name];
        int index=namespaces.GetIndex(ModelNamespaceUri);
        if(index<1||dataType.NamespaceIndex!=index||browseName.NamespaceIndex!=index||browseName.Name!=schema.PlcType||valueRank!=-1)
            throw new InvalidDataException($"{name}: unexpected scalar UDT type/name/namespace.");
        int required=name is "HMI_SET" or "HMI_CMD"?3:1;
        if((accessLevel&required)!=required||(userAccessLevel&required)!=required||
            (required==1&&((accessLevel|userAccessLevel)&2)!=0))
            throw new InvalidDataException($"{name}: require SET/CMD read-write and STS/DIAG read-only access.");
        if(definition.BaseDataType!=DataTypeIds.Structure||definition.StructureType!=StructureType.Structure||
            NodeId.IsNull(definition.DefaultEncodingId)||definition.DefaultEncodingId.NamespaceIndex!=index||definition.Fields.Count!=schema.Fields.Length)
            throw new InvalidDataException($"{name}: unsupported structure definition or binary encoding.");
        for(int i=0;i<schema.Fields.Length;i++) {
            var expected=schema.Fields[i];var actual=definition.Fields[i];
            if(actual.Name!=expected.Name||actual.DataType!=Builtin(expected.UaType)||actual.ValueRank!=-1||actual.IsOptional||
                actual.ArrayDimensions is {Count:>0}||actual.MaxStringLength>64)
                throw new InvalidDataException($"{name}: incompatible field #{i}: {expected.Name}/{expected.UaType}.");
        }
        return new(name,dataType,definition.DefaultEncodingId);
    }
    private static NodeId Builtin(string type)=>type switch {
        "Boolean"=>DataTypeIds.Boolean,"Byte"=>DataTypeIds.Byte,"UInt16"=>DataTypeIds.UInt16,
        "Int32"=>DataTypeIds.Int32,"UInt32"=>DataTypeIds.UInt32,"String"=>DataTypeIds.String,
        _=>throw new InvalidDataException("Unsupported labeller field type.")
    };
    public LabellerUdtValue Decode(string name,DataValue value) {
        if(!StatusCode.IsGood(value.StatusCode))throw new IOException($"{name}: OPC UA quality {value.StatusCode}.");
        if(value.Value is not ExtensionObject extension||extension.Encoding!=ExtensionObjectEncoding.Binary||extension.Body is not byte[] bytes||bytes.Length>8192||
            ExpandedNodeId.ToNodeId(extension.TypeId,_namespaces)!=_bindings[name].BinaryEncodingId)
            throw new InvalidDataException($"{name}: expected the validated binary ExtensionObject encoding.");
        try {
            using var stream=new MemoryStream(bytes,false);
            using var reader=new BinaryReader(stream,Utf8,true);
            var fields=new Dictionary<string,object>(StringComparer.Ordinal);
            foreach(var field in Schema[name].Fields)fields.Add(field.Name,field.UaType switch {
                "Boolean"=>ReadBoolean(reader),"Byte"=>reader.ReadByte(),"UInt16"=>reader.ReadUInt16(),
                "Int32"=>reader.ReadInt32(),"UInt32"=>reader.ReadUInt32(),"String"=>ReadString(reader),
                _=>throw new InvalidDataException("Unsupported field.")
            });
            if(stream.Position!=stream.Length)throw new InvalidDataException($"{name}: trailing UDT payload bytes.");
            return new(name,fields);
        } catch(Exception ex) when(ex is EndOfStreamException or DecoderFallbackException) {
            throw new InvalidDataException($"{name}: truncated or invalid UDT payload.",ex);
        }
    }
    private static bool ReadBoolean(BinaryReader reader)=>reader.ReadByte() switch {0=>false,1=>true,_=>throw new InvalidDataException("Invalid UA Boolean.")};
    private static string ReadString(BinaryReader reader) {
        int size=reader.ReadInt32();
        if(size is <0 or >256||size>reader.BaseStream.Length-reader.BaseStream.Position)throw new InvalidDataException("Invalid UA labeller string length.");
        string value=Utf8.GetString(reader.ReadBytes(size));
        if(value.Length>64)throw new InvalidDataException("PLC WSTRING[64] exceeded.");
        return value;
    }
    public ExtensionObject Encode(LabellerUdtValue value) {
        var schema=Schema[value.Name];
        if(value.Fields.Count!=schema.Fields.Length||schema.Fields.Any(f=>!value.Fields.ContainsKey(f.Name)))throw new InvalidDataException("UDT fields do not match the versioned contract.");
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream,Utf8,true);
        foreach(var field in schema.Fields) {
            object v=value.Fields[field.Name];
            switch(field.UaType,v) {
                case ("Boolean",bool b):writer.Write(b);break;
                case ("Byte",byte b):writer.Write(b);break;
                case ("UInt16",ushort n):writer.Write(n);break;
                case ("Int32",int n):writer.Write(n);break;
                case ("UInt32",uint n):writer.Write(n);break;
                case ("String",string s) when s.Length<=64:
                    byte[] bytes=Utf8.GetBytes(s);writer.Write(bytes.Length);writer.Write(bytes);break;
                default:throw new InvalidDataException($"{value.Name}.{field.Name}: incompatible {field.UaType} value.");
            }
        }
        return new ExtensionObject(new ExpandedNodeId(_bindings[value.Name].BinaryEncodingId),stream.ToArray());
    }
}
