namespace PackLabelling.Contracts;

public static class LogisticsRules {
    public const int Length=48;
    public const string PayloadField="ЛогистическийКод";
    public const string CaptionField="ПодписьЛогистическогоКода";
    public static void Validate(string? value) {
        if(value is null||value.Length!=Length||value.Any(c=>c is <'0' or >'9'))throw new InvalidDataException("Логистический код должен содержать ровно 48 цифр без разделителей; печать запрещена.");
    }
}
