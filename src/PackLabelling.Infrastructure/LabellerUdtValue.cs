using System.Collections.ObjectModel;

namespace PackLabelling.Infrastructure;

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

