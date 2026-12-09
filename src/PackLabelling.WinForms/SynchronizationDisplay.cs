using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal static class SynchronizationDisplay
{
    internal static string Short(DatabaseSyncView? sync)
    {
        if(sync?.LastAttempt is not {} attempt)return "";
        string result=attempt.Error is not null?"Ошибка выгрузки":attempt.Conflicts>0?$"Конфликты QR: {attempt.Conflicts}":
            attempt.Missing is {} missing?$"Сверка: нет в ERP {missing}":attempt.Added>0?$"Отправлено: {attempt.Added}":
            attempt.Existing>0?$"Подтверждено: {attempt.Existing}":"Нет новых рулонов";
        return $"{attempt.StartedUtc.ToLocalTime():HH:mm:ss} · {result} · К синхронизации: {sync.PendingRecords}";
    }

    internal static (string Text,Color Color) For(DatabaseSyncView? sync)
    {
        if(sync?.LastAttempt is not {} attempt)return ("Синхронизация · попыток ещё не было",Theme.Muted);
        string time=attempt.StartedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
        string result=attempt.Error is {} error?"Ошибка: "+error:
            attempt.Missing is {} missing?$"Сверка · В БД ERP: {attempt.Existing} · Не хватает: {missing} · Конфликты: {attempt.Conflicts}":
            attempt.Added==0&&attempt.Existing==0&&attempt.Conflicts==0?"Нет новых рулонов":
            $"Добавлено: {attempt.Added} · Уже в БД ERP: {attempt.Existing} · Конфликты: {attempt.Conflicts}";
        Color color=attempt.Error is not null||attempt.Conflicts>0?Theme.Red:
            sync.PendingRecords>0||attempt.Missing>0?Color.DarkOrange:Theme.Green;
        return ($"Синхронизация · {time} · {result} · К синхронизации: {sync.PendingRecords}",color);
    }
}
