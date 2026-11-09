namespace PackLabelling.Contracts;

public static class QrRules {
    public const int Length=27;
    public static void Validate(string? value) {
        if(value is null||value.Length!=Length)throw new InvalidDataException($"QR должен содержать ровно {Length} символов; получено {value?.Length??0}. Печать запрещена.");
    }
}
