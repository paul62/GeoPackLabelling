using Microsoft.Data.SqlClient;

namespace PackLabelling.Infrastructure;

public sealed class SqlConnectionParameters {
    public string Server {get;set;}="";
    public string Database {get;set;}="";
    public string Authentication {get;set;}="SqlPassword";
    public string Login {get;set;}="";
    public string Password {get;set;}="";
    public string AdditionalParameters {get;set;}="";
    public string Build(bool allowEmpty=false) {
        if(allowEmpty&&string.IsNullOrWhiteSpace(Server)&&string.IsNullOrWhiteSpace(Database)&&string.IsNullOrWhiteSpace(Login)&&Password.Length==0&&string.IsNullOrWhiteSpace(AdditionalParameters))return "";
        if(string.IsNullOrWhiteSpace(Server)||string.IsNullOrWhiteSpace(Database))throw new ArgumentException("Укажите сервер и имя SQL-базы.");
        if(Authentication is not ("SqlPassword" or "Windows"))throw new ArgumentException("Выберите SQL-авторизацию или Windows.");
        var required=new SqlConnectionStringBuilder{DataSource=Server.Trim(),InitialCatalog=Database.Trim(),IntegratedSecurity=Authentication=="Windows",PersistSecurityInfo=false};
        if(Authentication=="SqlPassword") {
            if(string.IsNullOrWhiteSpace(Login)||Password.Length==0)throw new ArgumentException("Укажите логин и пароль SQL-базы.");
            required.UserID=Login.Trim();required.Password=Password;
        }
        string extra=AdditionalParameters.Trim().Trim(';').Trim();
        if(extra.Length>8192)throw new ArgumentException("Дополнительные параметры SQL слишком длинные.");
        if(extra.Length==0)return required.ConnectionString;
        var parsed=new SqlConnectionStringBuilder(extra);
        foreach(string field in new[]{"Data Source","Initial Catalog","Integrated Security","User ID","Password","Persist Security Info"})
            if(parsed.ShouldSerialize(field))throw new ArgumentException("Параметр «"+field+"» задаётся основными полями подключения.");
        string combined=required.ConnectionString.TrimEnd(';')+";"+extra;
        _=new SqlConnectionStringBuilder(combined);return combined;
    }
    public static SqlConnectionParameters From(string? value) {
        if(string.IsNullOrWhiteSpace(value))return new();
        var b=new SqlConnectionStringBuilder(value);
        var result=new SqlConnectionParameters{Server=b.DataSource,Database=b.InitialCatalog,Authentication=b.IntegratedSecurity?"Windows":"SqlPassword",Login=b.UserID,Password=b.Password};
        foreach(string field in new[]{"Data Source","Initial Catalog","Integrated Security","User ID","Password","Persist Security Info"})b.Remove(field);
        result.AdditionalParameters=b.ConnectionString;return result;
    }
}
