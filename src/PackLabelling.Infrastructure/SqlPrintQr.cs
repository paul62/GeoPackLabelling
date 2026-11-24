using Microsoft.Data.SqlClient;

namespace PackLabelling.Infrastructure;

internal static class SqlPrintQr {
    internal static async Task ExecuteAsync(SqlCommand command,string unitNumber,CancellationToken ct) {
        try {await command.ExecuteNonQueryAsync(ct);}
        catch(SqlException ex) when(ex.Number==51042) {
            throw new InvalidOperationException($"QR уже зарегистрирован за другим заданием. Изделие {unitNumber}.",ex);
        }
        catch(SqlException ex) when(ex.Number==51043) {
            throw new InvalidDataException("QR превышает допустимый размер.",ex);
        }
    }
}
