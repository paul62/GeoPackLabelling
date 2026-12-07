using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;

namespace PackLabelling.Infrastructure;
internal static class ErpArticleColumns {
    internal static readonly (string Name,string Type,int Length)[] All=[
        ("LabelTemplate","char",100),
        ("PalletLabelTemplate","nvarchar",100),
        ("BatchNumber","int",0),
        ("BatchDate","date",0),
        ("QREnabled","int",0),
        ("QRSiteAddress","char",15),
        ("QRManufacturer","char",2),
        ("EANCodeSingle","char",13),
        ("EANCodeGroup","char",13),
        ("SinglePackQuantity","int",0),
        ("GroupPackQuantity","int",0),
        ("ProductCode","char",8),
        ("ProductEKN","nvarchar",ArticleFields.EknMaxLength),
        ("ProductCategory","char",100),
        ("ProductMark","char",100),
        ("ProductType","char",100),
        ("Standart","char",100),
        ("StandartNotify","char",100),
        ("RollDimensions","char",20),
        ("ProductMaterial","char",250),
        ("Mass1sqm","char",5),
        ("PalletNotify","char",250),
        ("ProductCategoryEN","nchar",100),
        ("ProductMarkEN","nchar",100),
        ("ProductTypeEN","nchar",50),
        ("StandartEN","nchar",100),
        ("StandartNotifyEN","nchar",100),
        ("ProductMaterialEN","nchar",250),
        ("PalletNotifyEN","nchar",250),
        ("ExpDate","nchar",15),
        ("ExpDateEN","nchar",150),
        ("QRErrorCorrection","nvarchar",1)
    ];
    internal static string SqlList=>string.Join(",",All.Select(c=>"["+c.Name+"]"));
    internal static readonly (string Name,string Type,int Length)[] Local=All.Where(c=>c.Name is not ("BatchNumber" or "BatchDate")).ToArray();
    internal static string LocalList=>string.Join(",",Local.Select(c=>"["+c.Name+"]"));
    internal static async Task<string> ProjectionAsync(SqlConnection connection,string table,CancellationToken ct,bool includeBatchTimestamp=false,
        string rollTemplateColumn="LabelTemplate",string palletTemplateColumn="PalletLabelTemplate") {
        using var metadata=new SqlCommand("SELECT name,TYPE_NAME(system_type_id) FROM sys.columns WHERE object_id=OBJECT_ID(@table)",connection){CommandTimeout=2};
        metadata.Parameters.AddWithValue("@table",table);
        var types=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        await using var reader=await metadata.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))types[reader.GetString(0)]=reader.GetString(1);
        string Project(string name,string type,int length) {
            string source=name switch {"LabelTemplate"=>rollTemplateColumn,"PalletLabelTemplate"=>palletTemplateColumn,_=>name};
            bool optional=name is "QRErrorCorrection" or "ProductCode"||name=="PalletLabelTemplate"&&source==name;
            return optional&&!types.ContainsKey(source)
                ?$"CAST(NULL AS {type}({length})) AS [{name}]"
                :$"[{source.Replace("]","]]")}] AS [{name}]";
        }
        string columns=string.Join(",",All.Select(c=>Project(c.Name,c.Type,c.Length)));
        if(!includeBatchTimestamp)return columns;
        static bool HasTime(string? type)=>type is "datetime" or "datetime2" or "smalldatetime";
        string timestamp=HasTime(types.GetValueOrDefault("BatchTimestamp"))?"[BatchTimestamp]":
            HasTime(types.GetValueOrDefault("BatchDate"))?"[BatchDate]":"NULL";
        return columns+",CAST("+timestamp+" AS datetime2) AS [BatchTimestamp]";
    }
}
