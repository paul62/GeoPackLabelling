using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using WixToolset.Dtf.WindowsInstaller;
using FileAttributes = System.IO.FileAttributes;
using TimeoutException = System.TimeoutException;

namespace PackLabelling.Installer;

public static class InstallerActions
{
    private const string ServiceName = "PackLabelling.Equipment";
    private const string AppKey = @"SOFTWARE\PackLabelling";
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;
    private const string DatabaseName = "PackLabelling";
    private const string ServiceExecutable = @"Service\PackLabelling.Service.exe";
    private const string ProtectedConfig = @"Service\LocalConfig\appsettings.Local.json";
    private const string DefaultConfig = @"Service\appsettings.json";

    private static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

    [CustomAction]
    public static ActionResult Locate(Session session) => Run(session, () =>
    {
        if (session["INSTALLFOLDER"].Length != 0) return;
        string folder = Registry.GetValue(AppKeyPath, "InstallDirectory", "") as string;
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
        if (key != null)
        {
            string image = Environment.ExpandEnvironmentVariables(key.GetValue("ImagePath") as string ?? "");
            int executable = image.IndexOf("\\" + ServiceExecutable, StringComparison.OrdinalIgnoreCase);
            if (executable > 0) folder = image.Substring(0, executable).Trim('"');
        }
        if (!string.IsNullOrWhiteSpace(folder)) session["INSTALLFOLDER"] = folder;
    });

    [CustomAction]
    public static ActionResult Plan(Session session) => Run(session, () =>
    {
        var root = Path.GetFullPath(session["INSTALLFOLDER"]).TrimEnd(Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ||
            root.Equals(Path.GetPathRoot(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a local application directory.");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Choose a local directory without filesystem links.");

        var remove = session["REMOVE"].Split(',').Contains("ALL");
        var installed = InstalledService(root);
        bool wasRunning = installed && ServiceStatus(ServiceName) == ServiceControllerStatus.Running;
        bool createDatabase = false;
        if (!remove)
        {
            bool registryConfig = Registry.GetValue(AppKeyPath + @"\Configuration", "Active", null) is byte[];
            string configPath = Path.Combine(root, ProtectedConfig);
            if (!registryConfig && File.Exists(configPath) && !HasConnection(configPath))
                throw new InvalidOperationException("The existing LocalConfig does not contain a SQL connection. Correct it before upgrading.");
            createDatabase = !registryConfig && !HasConnection(configPath) &&
                !HasConnection(Path.Combine(root, DefaultConfig));
        }
        string instance = !remove && (!installed || createDatabase)
            ? SelectSqlInstance(session["SQLINSTANCE"]) : "";
        string station = session["STATIONID"];
        if (station.Length == 0) station = "station-" + Environment.MachineName;
        station = station.ToLowerInvariant();
        if (createDatabase && !Regex.IsMatch(station, @"\A[a-z0-9_.-]{1,64}\z"))
            throw new InvalidOperationException("STATIONID must contain 1–64 letters, digits, periods, hyphens or underscores.");

        var data = new CustomActionData
        {
            ["Root"] = root, ["Existing"] = installed ? "1" : "0",
            ["Running"] = wasRunning ? "1" : "0", ["CreateDb"] = createDatabase ? "1" : "0",
            ["Sql"] = instance, ["Station"] = station, ["UpgradeDb"] = !remove && !createDatabase ? "1" : "0"
        };
        foreach (var action in new[] { "PrepareStation", "CreateDatabase", "UpgradeDatabase", "CompleteStation", "RollbackStation", "QuiesceRollback", "RemoveService" })
            session[action] = data.ToString();
        session["CREATELOCALDATABASE"] = createDatabase ? "1" : "";
    });

    [CustomAction]
    public static ActionResult Prepare(Session session) => Run(session, () =>
    {
        var plan = session.CustomActionData;
        string root = plan["Root"];
        foreach (var name in new[] { "PackLabelling.WinForms", "PackLabelling.Service" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.HasExited) continue;
                    string path;
                    try { path = process.MainModule.FileName; }
                    catch (InvalidOperationException) when (process.HasExited) { continue; }
                    if (!path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.EndsWith("WinForms", StringComparison.Ordinal) || plan["Existing"] != "1")
                        throw new InvalidOperationException("Close PackLabelling before installation or removal.");
                }
            }
        }

        if (plan["Existing"] == "1" && ServiceStatus(ServiceName) == ServiceControllerStatus.Running)
        {
            AssertIdle(ReadSnapshot(PipeName(root), 6000));
            StopService();
        }

        if (plan["CreateDb"] == "1")
            StartService(SqlService(plan["Sql"]));
        else if (plan["UpgradeDb"] == "1" && plan["Existing"] == "1")
        {
            using var equipment=new ServiceController(ServiceName);
            foreach (var dependency in equipment.ServicesDependedOn)
            {
                using (dependency)
                {
                    if(dependency.ServiceName=="MSSQLSERVER" || dependency.ServiceName.StartsWith("MSSQL$",StringComparison.OrdinalIgnoreCase))
                        StartService(dependency.ServiceName);
                }
            }
        }
    });

    [CustomAction]
    public static ActionResult ConfigureDatabase(Session session) => Run(session, () =>
    {
        var plan = session.CustomActionData;
        string instance = plan["Sql"];
        using var master = Connect(instance, "master");
        using (var command = master.CreateCommand())
        {
            command.CommandText = @"IF CONVERT(int,SERVERPROPERTY('EngineEdition'))<>4
 OR CONVERT(int,SERVERPROPERTY('ProductMajorVersion')) NOT IN (16,17)
 THROW 51000,'Use the local SQL Server Express 2022 or 2025 instance.',1;
IF COALESCE(IS_SRVROLEMEMBER('sysadmin'),0)<>1
 THROW 51000,'Run PackLabelling Setup as a SQL administrator of this instance.',1;
IF DB_ID(N'PackLabelling') IS NULL
BEGIN
 EXEC(N'CREATE DATABASE [PackLabelling]');
 ALTER DATABASE [PackLabelling] SET RECOVERY SIMPLE;
END;
IF SUSER_ID(N'NT AUTHORITY\SYSTEM') IS NULL
 CREATE LOGIN [NT AUTHORITY\SYSTEM] FROM WINDOWS;";
            command.CommandTimeout = 90;
            command.ExecuteNonQuery();
        }

        using var database = Connect(instance, DatabaseName);
        using (var guard = database.CreateCommand())
        {
            guard.CommandText = @"IF OBJECT_ID(N'marking.station_settings',N'U') IS NOT NULL
 EXEC sp_executesql N'IF EXISTS(SELECT 1 FROM marking.station_settings
 WHERE id=1 AND (station_id<>@id OR schema_version<>1))
 THROW 51000,''Station ID differs from the existing PackLabelling database.'',1;',
 N'@id nvarchar(64)', @id=@station;";
            guard.Parameters.AddWithValue("@station", plan["Station"]);
            guard.ExecuteNonQuery();
        }
        ApplyLocalSchema(database);
        using (var command = database.CreateCommand())
        {
            command.CommandText = @"SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF EXISTS(SELECT 1 FROM marking.station_settings WITH(UPDLOCK,HOLDLOCK)
 WHERE id=1 AND (station_id<>@station OR schema_version<>1))
 THROW 51000,'Station ID differs from the existing PackLabelling database.',1;
IF NOT EXISTS(SELECT 1 FROM marking.station_settings WITH(UPDLOCK,HOLDLOCK) WHERE id=1)
 INSERT marking.station_settings(id,station_id,schema_version) VALUES(1,@station,1);
IF DATABASE_PRINCIPAL_ID(N'NT AUTHORITY\SYSTEM') IS NULL
 CREATE USER [NT AUTHORITY\SYSTEM] FOR LOGIN [NT AUTHORITY\SYSTEM];
IF COALESCE(IS_ROLEMEMBER(N'packlabelling_runtime',N'NT AUTHORITY\SYSTEM'),0)<>1
 ALTER ROLE [packlabelling_runtime] ADD MEMBER [NT AUTHORITY\SYSTEM];
COMMIT;";
            command.Parameters.AddWithValue("@station", plan["Station"]);
            command.ExecuteNonQuery();
        }
    });

    [CustomAction]
    public static ActionResult UpgradeDatabase(Session session) => Run(session, () =>
    {
        var plan=session.CustomActionData;
        string root=plan["Root"];
        var (settings,station)=ReadUpgradeTarget(root);
        string host=settings.DataSource.Split('\\',',')[0];
        if(!new[]{".","(local)","localhost","127.0.0.1","::1",Environment.MachineName}.Contains(host,StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Сервер локальной базы должен быть на этом компьютере.");
        if(string.IsNullOrWhiteSpace(settings.InitialCatalog)||
            new[]{"master","tempdb","model","msdb"}.Contains(settings.InitialCatalog,StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Укажите отдельную локальную базу PackLabelling.");
        settings.ConnectTimeout=5;
        settings.PersistSecurityInfo=false;
        string password=settings.Password;
        try
        {
            try { ApplyLocalSchemaUpgrade(settings,station); }
            catch(SqlException ex) when(!settings.IntegratedSecurity && ex.Errors.Cast<SqlError>().Any(e=>e.Number is 229 or 262 or 4902 or 15151 or 15247 or 18456))
            {
                settings.Remove("User ID");
                settings.Remove("Password");
                settings.IntegratedSecurity=true;
                ApplyLocalSchemaUpgrade(settings,station);
            }
        }
        catch(SqlException ex)
        {
            string message=ex.Message;
            if(password.Length>0)message=message.Replace(password,"[скрыто]");
            throw new InvalidOperationException("Не удалось обновить локальную базу. "+message);
        }
    });

    private static (SqlConnectionStringBuilder Settings,string Station) ReadUpgradeTarget(string root)
    {
        if(Registry.GetValue(AppKeyPath + @"\Configuration","Active",null) is byte[] encrypted)
        {
            var json=ProtectedData.Unprotect(encrypted,Encoding.UTF8.GetBytes("PackLabelling.Configuration.v1"),DataProtectionScope.LocalMachine);
            try
            {
                var configuration=Json().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(json));
                var database=(Dictionary<string,object>)configuration["localDatabase"];
                var application=(Dictionary<string,object>)configuration["application"];
                var builder=UpgradeConnection(Text(database,"additionalParameters"));
                builder.DataSource=Text(database,"server").Trim();
                builder.InitialCatalog=Text(database,"database").Trim();
                builder.IntegratedSecurity=Text(database,"authentication")=="Windows";
                if(!builder.IntegratedSecurity)
                {
                    builder.UserID=Text(database,"login").Trim();
                    builder.Password=Text(database,"password");
                }
                return (builder,Text(application,"stationId"));
            }
            finally { Array.Clear(json,0,json.Length); }
        }

        string path=Path.Combine(root,ProtectedConfig);
        if(!File.Exists(path))path=Path.Combine(root,DefaultConfig);
        using var key=Registry.LocalMachine.OpenSubKey(ServiceKey);
        string image=Environment.ExpandEnvironmentVariables(key?.GetValue("ImagePath") as string ?? "");
        var match=Regex.Match(image,@"\s--config\s+(?:""([^""]+)""|(\S+))",RegexOptions.CultureInvariant);
        if(match.Success)
            path=Path.Combine(root,"Service",match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value);
        var file=ReadJson(path);
        string connection=Text(file,"LocalSqlConnectionString");
        return (UpgradeConnection(connection),Text(file,"StationId"));
    }

    private static string Text(Dictionary<string,object> settings,string key) =>
        settings.FirstOrDefault(pair=>pair.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).Value as string ?? "";

    private static SqlConnectionStringBuilder UpgradeConnection(string value)
    {
        var parameters=new System.Data.Common.DbConnectionStringBuilder{ConnectionString=value.Trim().Trim(';')};
        var settings=new SqlConnectionStringBuilder{Encrypt=true};
        foreach(string keyword in parameters.Keys)
        {
            object parameter=parameters[keyword];
            string key=keyword;
            if(key.Equals("Trust Server Certificate",StringComparison.OrdinalIgnoreCase))
                key="TrustServerCertificate";
            else if(key.Equals("Encrypt",StringComparison.OrdinalIgnoreCase))
            {
                if(string.Equals(parameter.ToString(),"Mandatory",StringComparison.OrdinalIgnoreCase))parameter=true;
                else if(string.Equals(parameter.ToString(),"Optional",StringComparison.OrdinalIgnoreCase))parameter=false;
            }
            settings[key]=parameter;
        }
        return settings;
    }

    private static void ApplyLocalSchemaUpgrade(SqlConnectionStringBuilder settings,string station)
    {
        using var connection=new SqlConnection(settings.ConnectionString);
        connection.Open();
        using var command=connection.CreateCommand();
        command.CommandTimeout=20;
        command.CommandText=@"
SET XACT_ABORT ON;
IF OBJECT_ID(N'marking.station_settings',N'U') IS NULL OR OBJECT_ID(N'dbo.LabelData',N'U') IS NULL
 THROW 51000,N'Отсутствуют таблицы локальной базы PackLabelling или нет прав на их чтение.',1;
DECLARE @stored nvarchar(64);
SELECT @stored=station_id FROM marking.station_settings WHERE id=1 AND schema_version=1;
IF @stored IS NULL OR (@station<>N'' AND @stored<>@station)
 THROW 51000,N'StationId настроек не совпадает с локальной базой или версия схемы не поддерживается.',1;";
        command.Parameters.Add("@station",System.Data.SqlDbType.NVarChar,64).Value=
            station is "station-unconfigured" or "REPLACE_WITH_UNIQUE_PC_ID"?"":station;
        command.ExecuteNonQuery();
        ApplyLocalSchema(connection);
    }

    private static void ApplyLocalSchema(SqlConnection database)
    {
        using var schema = new StreamReader(typeof(InstallerActions).Assembly.GetManifestResourceStream("LocalSchema.sql"));
        using var command = database.CreateCommand();
        command.CommandTimeout = 600;
        command.CommandText = schema.ReadToEnd();
        command.ExecuteNonQuery();
    }

    [CustomAction]
    public static ActionResult Complete(Session session) => Run(session, () =>
    {
        var plan = session.CustomActionData;
        string root = plan["Root"];
        if (plan["CreateDb"] == "1")
        {
            string target = Path.Combine(root, ProtectedConfig);
            if (!File.Exists(target))
            {
                string directory = Path.GetDirectoryName(target);
                if (Directory.Exists(directory) && new DirectoryInfo(directory).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidOperationException("LocalConfig must be a local directory.");

                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                security.SetOwner(admins);
                foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                DirectoryInfo configDirectory = Directory.CreateDirectory(directory);
                configDirectory.SetAccessControl(security);

                var settings = ReadJson(Path.Combine(root, DefaultConfig));
                settings["StationId"] = plan["Station"];
                settings["LocalSqlConnectionString"] = Connection(plan["Sql"], DatabaseName);
                string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, Json().Serialize(settings), new UTF8Encoding(false));
                    File.Move(temporary, target);
                }
                finally { File.Delete(temporary); }
            }
        }

        string executable=Path.Combine(root,ServiceExecutable);
        if (!File.Exists(executable)) throw new FileNotFoundException("The installed service executable is missing.",executable);
        using (var view=Process.Start(new ProcessStartInfo(executable,"--publish-settings-view")
            { UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(executable) }))
        {
            if (!view.WaitForExit(15000))
            {
                view.Kill();
                throw new InvalidOperationException("Settings view initialization timed out.");
            }
            if (view.ExitCode!=0) throw new InvalidOperationException("Settings view initialization failed. See the service log.");
        }
        if (plan["Existing"] != "1")
        {
            string config = File.Exists(Path.Combine(root, ProtectedConfig)) ? ProtectedConfig : DefaultConfig;
            string args = "\"" + executable + "\" --config \"" + config.Substring("Service\\".Length) + "\"";
            RegisterService(args, SqlService(plan["Sql"]));
        }
        if (plan["Existing"] != "1" || plan["Running"] == "1")
        {
            StartService(ServiceName);
            var timer = Stopwatch.StartNew();
            string databaseError = null;
            while (true)
            {
                try
                {
                    var snapshot = ReadSnapshot(PipeName(root), 3500);
                    if (Flag(snapshot, "databaseConnected")) break;
                    if(snapshot.TryGetValue("localDatabaseError",out object reason) && reason is string detail)
                        databaseError=detail;
                }
                catch (Exception ex) when (timer.Elapsed < TimeSpan.FromSeconds(45) &&
                    (ex is IOException || ex is TimeoutException)) { }
                if (timer.Elapsed >= TimeSpan.FromSeconds(45))
                    throw new InvalidOperationException("Локальная база не готова. "+(databaseError??"Подробности в журнале службы."));
                Thread.Sleep(500);
            }
        }
    });

    [CustomAction]
    public static ActionResult RollbackStop(Session session) => Run(session, () =>
    {
        if (InstalledService(session.CustomActionData["Root"])) StopService();
    });

    [CustomAction]
    public static ActionResult Rollback(Session session) => Run(session, () =>
    {
        var plan = session.CustomActionData;
        if (plan["Existing"] != "1" && InstalledService(plan["Root"]))
        {
            StopService();
            DeleteRegistration();
        }
        else if (plan["Running"] == "1")
        {
            StartService(ServiceName);
        }
    });

    [CustomAction]
    public static ActionResult Unregister(Session session) => Run(session, () =>
    {
        var plan = session.CustomActionData;
        if (InstalledService(plan["Root"]))
        {
            StopService();
            DeleteRegistration();
        }
    });

    private static string AppKeyPath => @"HKEY_LOCAL_MACHINE\" + AppKey;

    private static ActionResult Run(Session session, Action action)
    {
        try
        {
            action();
            return ActionResult.Success;
        }
        catch (Exception ex)
        {
            session.Log("PackLabelling installer: " + ex);
            using var record = new Record(1);
            record[0] = "[1]";
            record[1] = ex.Message;
            session.Message(InstallMessage.Error, record);
            return ActionResult.Failure;
        }
    }

    private static bool InstalledService(string root)
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
        if (key == null) return false;
        string image = Environment.ExpandEnvironmentVariables(key.GetValue("ImagePath") as string ?? "");
        string path = Path.Combine(root, ServiceExecutable);
        if (!(image.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            image.StartsWith(path + " ", StringComparison.OrdinalIgnoreCase) ||
            image.StartsWith("\"" + path + "\"", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The existing PackLabelling service points to a different directory. Set INSTALLFOLDER to the current installation directory.");
        return true;
    }

    private static string SelectSqlInstance(string selected)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
        var names = key == null ? Array.Empty<string>() : key.GetValueNames();
        if (selected.Length > 0) names = names.Where(n => n.Equals(selected, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var standard in new[] { "PACKLABELLING", "MSSQLSERVER", "SQLEXPRESS" })
            if (names.Contains(standard, StringComparer.OrdinalIgnoreCase)) return standard;
        if (names.Length == 1 && Regex.IsMatch(names[0], @"\A[A-Za-z][A-Za-z0-9_]{0,15}\z"))
            return names[0];
        throw new InvalidOperationException(names.Length > 1
            ? "Several SQL instances were found. Specify the Express instance with SQLINSTANCE."
            : "No local SQL Server instance was found. Install SQL Server Express 2022 or 2025.");
    }

    private static string SqlService(string instance) => instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase)
        ? "MSSQLSERVER" : "MSSQL$" + instance;

    private static string Connection(string instance, string database) => new SqlConnectionStringBuilder
    {
        // The released app accepts local host names without a protocol prefix.
        // SQL Client selects shared memory first for these local endpoints.
        DataSource = instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? "." : @".\" + instance,
        InitialCatalog = database, IntegratedSecurity = true, ConnectTimeout = 5, Encrypt = true,
        TrustServerCertificate = true, PersistSecurityInfo = false, ApplicationName = "PackLabelling"
    }.ConnectionString;

    private static SqlConnection Connect(string instance, string database)
    {
        var connection = new SqlConnection(Connection(instance, database));
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static Dictionary<string, object> ReadJson(string path) =>
        Json().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));

    private static bool HasConnection(string path) =>
        File.Exists(path) && ReadJson(path).TryGetValue("LocalSqlConnectionString", out object value) &&
        value is string connection && !string.IsNullOrWhiteSpace(connection);

    private static string PipeName(string root)
    {
        string name = Registry.GetValue(AppKeyPath, "PipeName", "") as string;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        string path = Path.Combine(root, ProtectedConfig);
        if (!File.Exists(path)) path = Path.Combine(root, DefaultConfig);
        if (File.Exists(path) && ReadJson(path).TryGetValue("PipeName", out object value) &&
            value is string pipe && !string.IsNullOrWhiteSpace(pipe)) return pipe;
        return ServiceName;
    }

    private static Dictionary<string, object> ReadSnapshot(string pipeName, int timeout)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(timeout);
        string id = Guid.NewGuid().ToString();
        byte[] request = Encoding.UTF8.GetBytes(Json().Serialize(new { id, kind = "Snapshot" }));
        pipe.Write(BitConverter.GetBytes(request.Length), 0, 4);
        pipe.Write(request, 0, request.Length);
        pipe.Flush();
        byte[] Read(int count)
        {
            var bytes = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                var read = pipe.ReadAsync(bytes, offset, count - offset);
                if (!read.Wait(timeout)) throw new TimeoutException("Timed out reading the service snapshot.");
                if (read.Result == 0) throw new IOException("The service disconnected.");
                offset += read.Result;
            }
            return bytes;
        }
        int size = BitConverter.ToInt32(Read(4), 0);
        if (size < 1 || size > 8 * 1024 * 1024) throw new IOException("Invalid service snapshot.");
        var response = Json().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Read(size)));
        if (!Equals(response["id"], id) || !Flag(response, "accepted")) throw new IOException("The service rejected the status query.");
        return (Dictionary<string, object>)response["snapshot"];
    }

    private static bool Flag(Dictionary<string, object> dictionary, string key) =>
        dictionary.TryGetValue(key, out object value) && value is bool flag && flag;

    private static void AssertIdle(Dictionary<string, object> snapshot)
    {
        if (Flag(snapshot, "running") ||
            snapshot["markers"] is System.Collections.IEnumerable markers && markers.OfType<Dictionary<string, object>>().Any(m => Flag(m, "busy") || Flag(m, "canApply")) ||
            snapshot.TryGetValue("marking", out var state) && state is Dictionary<string, object> marking &&
            (!Flag(marking, "rollCanChange") || !Flag(marking, "palletCanChange")))
            throw new InvalidOperationException("Finish the current marking cycle and pause marking before installation or removal.");
    }

    private static ServiceControllerStatus? ServiceStatus(string name)
    {
        using var controller = new ServiceController(name);
        try { return controller.Status; }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception native && native.NativeErrorCode == 1060)
        { return null; }
    }

    private static void StartService(string name)
    {
        using var controller = new ServiceController(name);
        switch (controller.Status)
        {
            case ServiceControllerStatus.Running: return;
            case ServiceControllerStatus.StartPending: break;
            default: controller.Start(); break;
        }
        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
    }

    private static void StopService()
    {
        var status = ServiceStatus(ServiceName);
        if (!status.HasValue || status == ServiceControllerStatus.Stopped) return;
        using var controller = new ServiceController(ServiceName);
        if (status != ServiceControllerStatus.StopPending) controller.Stop();
        controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45));
    }

    private const uint ScManagerConnect = 1;
    private const uint ScManagerCreate = 2;
    private const uint ServiceChangeConfig = 2;
    private const uint ServiceStart = 16;
    private const uint DeleteAccess = 0x10000;
    private const uint ServiceWin32OwnProcess = 16;
    private const uint ServiceAutoStart = 2;
    private const uint ServiceErrorNormal = 1;
    private const uint ServiceFailureActions = 2;
    private const uint RestartServiceAction = 1;

    private static void RegisterService(string commandLine, string dependency)
    {
        using var manager = OpenSCManager(null, null, ScManagerCreate);
        CheckHandle(manager);
        using var service = CreateService(manager, ServiceName, "PackLabelling Equipment",
            ServiceChangeConfig | ServiceStart, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal,
            commandLine, null, IntPtr.Zero, dependency + "\0", null, null);
        CheckHandle(service);

        int[] delays = { 5000, 15000, 60000 };
        int size = Marshal.SizeOf(typeof(RecoveryAction));
        IntPtr recovery = Marshal.AllocHGlobal(size * delays.Length);
        try
        {
            for (int i = 0; i < delays.Length; i++)
                Marshal.StructureToPtr(new RecoveryAction
                    { Type = RestartServiceAction, Delay = (uint)delays[i] }, IntPtr.Add(recovery, i * size), false);
            var actions = new FailureActions { ResetPeriod = 86400, Count = (uint)delays.Length, Actions = recovery };
            if (!ChangeServiceConfig2(service, ServiceFailureActions, ref actions))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(recovery); }
    }

    private static void DeleteRegistration()
    {
        using var manager = OpenSCManager(null, null, ScManagerConnect);
        CheckHandle(manager);
        using var service = OpenService(manager, ServiceName, DeleteAccess);
        CheckHandle(service);
        if (!DeleteService(service)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static void CheckHandle(ServiceHandle handle)
    {
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FailureActions
    {
        public uint ResetPeriod;
        public IntPtr RebootMessage;
        public IntPtr Command;
        public uint Count;
        public IntPtr Actions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecoveryAction
    {
        public uint Type;
        public uint Delay;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManager(string machine, string database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle CreateService(ServiceHandle manager, string name, string displayName,
        uint access, uint type, uint start, uint error, string commandLine, string group, IntPtr tag,
        string dependencies, string account, string password);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig2(ServiceHandle service, uint level, ref FailureActions actions);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(ServiceHandle service);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
