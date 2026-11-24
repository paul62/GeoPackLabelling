using Microsoft.Data.SqlClient;
using PackLabelling.Infrastructure;
internal static class CurrentErpPreviewSqlChecks {
    public static async Task<int> RunAsync() {
        string connection=Environment.GetEnvironmentVariable("PACKLABELLING_TEST_MSSQL_CONNECTION")??throw new InvalidOperationException("Missing isolated SQL test connection.");
        if(new SqlConnectionStringBuilder(connection).InitialCatalog!="packlabelling_tests")throw new InvalidOperationException("Only the isolated packlabelling_tests database is allowed.");
        try {
            await using var c=new SqlConnection(connection);await c.OpenAsync();
            try {
                using(var create=new SqlCommand("DROP TABLE IF EXISTS dbo.PreviewCurrentTest; SELECT TOP(0) * INTO dbo.PreviewCurrentTest FROM dbo.BF_LabelData; INSERT dbo.PreviewCurrentTest(ProductEKN,BatchNumber,BatchDate,ProductCategory) VALUES('000071',71,'20261110','PREVIEW')",c))await create.ExecuteNonQueryAsync();
                var source=new ErpArticleSource(connection,"dbo.PreviewCurrentTest");
                var row=await source.ReadCurrentArticleAsync(default);
                if(row?.Code!="000071"||row.Value("BatchDate")!="2026-11-10")throw new Exception("Unique current ERP row lost its exact code/date.");
                if(row.BatchTimeLocal is not null)throw new Exception("A date-only ERP column was treated as a timestamp.");
                using(var time=new SqlCommand("ALTER TABLE dbo.PreviewCurrentTest ADD BatchTimestamp datetime2(0)",c))await time.ExecuteNonQueryAsync();
                using(var time=new SqlCommand("UPDATE dbo.PreviewCurrentTest SET BatchTimestamp='2026-11-10T20:00:00'",c))await time.ExecuteNonQueryAsync();
                if((await source.ReadCurrentArticleAsync(default))?.BatchTimeLocal!=new DateTime(2026,11,10,20,0,0))
                    throw new Exception("The ERP batch timestamp was not preserved.");
                using(var time=new SqlCommand("ALTER TABLE dbo.PreviewCurrentTest DROP COLUMN BatchTimestamp; ALTER TABLE dbo.PreviewCurrentTest ALTER COLUMN BatchDate datetime2(0) NULL",c))await time.ExecuteNonQueryAsync();
                using(var time=new SqlCommand("UPDATE dbo.PreviewCurrentTest SET BatchDate='2026-11-10T08:00:00'",c))await time.ExecuteNonQueryAsync();
                if((await source.ReadCurrentArticleAsync(default))?.BatchTimeLocal!=new DateTime(2026,11,10,8,0,0))
                    throw new Exception("A datetime-based BatchDate lost its time.");
                using(var level=new SqlCommand("UPDATE dbo.PreviewCurrentTest SET QRErrorCorrection=N'H'",c))await level.ExecuteNonQueryAsync();
                if((await source.ReadCurrentArticleAsync(default))?.Value("QRErrorCorrection")!="H")throw new Exception("ERP QR protection was not read.");
                using(var oldSchema=new SqlCommand("ALTER TABLE dbo.PreviewCurrentTest DROP COLUMN QRErrorCorrection,ProductCode",c))await oldSchema.ExecuteNonQueryAsync();
                if((await source.ReadCurrentArticleAsync(default))?.Value("QRErrorCorrection") is not null)throw new Exception("Legacy ERP without the optional QR field did not fall back.");
                if(!await new MsSqlRemoteStore(connection,false,true,"dbo.PreviewCurrentTest").PingAsync(default))throw new Exception("Connection diagnostics rejected legacy ERP without the optional QR field.");
                using(var insert=new SqlCommand("INSERT dbo.PreviewCurrentTest(ProductEKN,BatchNumber,BatchDate,ProductCategory) VALUES('000072',72,'20261110','SECOND')",c))await insert.ExecuteNonQueryAsync();
                bool rejected=false;try{await source.ReadCurrentArticleAsync(default);}catch(InvalidDataException){rejected=true;}
                if(!rejected)throw new Exception("Multiple current ERP rows were silently accepted.");
                using(var clear=new SqlCommand("DELETE dbo.PreviewCurrentTest",c))await clear.ExecuteNonQueryAsync();
                if(await source.ReadCurrentArticleAsync(default) is not null)throw new Exception("Empty ERP source fabricated a product.");
            } finally {using var drop=new SqlCommand("DROP TABLE IF EXISTS dbo.PreviewCurrentTest",c);await drop.ExecuteNonQueryAsync();}
            Console.WriteLine("PASS DB Current ERP preview requires exactly one row without selecting production");return 0;
        } catch(Exception ex){Console.WriteLine("FAIL DB Current ERP preview: "+ex.Message);return 1;}
    }
}
