namespace PackLabelling.Contracts;

public sealed record ApplicatorAlarmView(MarkerId Marker, bool Known, ushort? Code = null, string? Message = null);

public sealed record ApplicatorJournalEntry(long Id, DateTimeOffset Time, MarkerId Marker, string Event, string Message);

public sealed record ApplicatorJournalView(ApplicatorJournalEntry[] Alarms, ApplicatorJournalEntry[] Work);
