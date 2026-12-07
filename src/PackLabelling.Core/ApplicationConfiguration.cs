namespace PackLabelling.Core;

public interface IApplicationConfigurationStore {
    Task SaveAsync(string configuration,long expectedRevision,CancellationToken ct);
}

public static class ApplicationConfigurationPolicy {
    public static bool RequiresAdministrator(PackLabelling.Contracts.CommandKind kind)=>kind is
        PackLabelling.Contracts.CommandKind.GetEquipmentSettings or PackLabelling.Contracts.CommandKind.SaveEquipmentSettings or
        PackLabelling.Contracts.CommandKind.ListWindowsPrinters or PackLabelling.Contracts.CommandKind.SaveApplicationSettings or PackLabelling.Contracts.CommandKind.StopForSettings or
        PackLabelling.Contracts.CommandKind.RestartEquipmentService or PackLabelling.Contracts.CommandKind.CheckDatabaseConnections or PackLabelling.Contracts.CommandKind.ReconcilePrintedRolls or
        PackLabelling.Contracts.CommandKind.ListArticleTemplates or PackLabelling.Contracts.CommandKind.ReadArticleForEdit or PackLabelling.Contracts.CommandKind.UpdateLocalArticle or PackLabelling.Contracts.CommandKind.DeleteLocalArticle;
}
