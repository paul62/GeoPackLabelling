namespace PackLabelling.Contracts;

public static class QrRules {
    public const int Length=27;
    public const string VariablePartField="QRVariablePart";
    // The varying suffix contains both the time identifier and the random part.
    public static void BindVariablePart(IDictionary<string,string> fields,string? value=null) {
        fields.Remove(VariablePartField);
        string? qr=value??(fields.TryGetValue("УникКод",out var original)?original:null);
        if(qr is null||qr.Length!=Length||
            !fields.TryGetValue("QRSiteAddress",out var site)||string.IsNullOrWhiteSpace(site)||
            !fields.TryGetValue("QRManufacturer",out var manufacturer)||string.IsNullOrWhiteSpace(manufacturer))return;
        string prefix=site+manufacturer;
        if(prefix.Length<qr.Length&&qr.StartsWith(prefix,StringComparison.Ordinal))fields[VariablePartField]=qr[prefix.Length..];
    }
    public static void Validate(string? value) {
        if(value is null||value.Length!=Length)throw new InvalidDataException($"QR должен содержать ровно {Length} символов; получено {value?.Length??0}. Печать запрещена.");
    }
}
