using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;

public sealed record ApplicationSettingRow(string[] Path,string Group,string Caption,JsonValueKind Kind,bool Secret=false,bool ReadOnly=false,bool Map=false,string[]? Choices=null,bool AllowCustom=false);

// Typed values are edited as fields; dictionaries are expanded and managed with Add/Delete.
public sealed class ApplicationSettingsEditor {
    private readonly JsonObject _root;
    private static readonly Dictionary<string,string> QrProtection=new(StringComparer.Ordinal) {
        ["L"]="L — около 7%",["M"]="M — около 15%",["Q"]="Q — около 25%",["H"]="H — около 30%"
    };
    public ApplicationSettingsEditor(RegisteredApplicationSettings settings) {
        _root=(JsonSerializer.SerializeToNode(settings,WireJson.Options) as JsonObject)??throw new InvalidDataException("Пустые настройки.");
        var profiles=new JsonObject();foreach(var pair in settings.Application.MxlProfiles)profiles[pair.Key]=JsonSerializer.SerializeToNode(JsonSerializer.Deserialize<LabelProfile>(pair.Value,WireJson.Options)??new(),WireJson.Options);
        _root["profiles"]=profiles;
    }
    public string[] PrinterNames {get;set;}=[];
    public IReadOnlyDictionary<string,string>? QrFields {get;set;}
    public string[] TemplateNames {get;set;}=[];
    public string[] ProfileNames=>((_root["profiles"] as JsonObject)?.Select(x=>x.Key)??[]).ToArray();
    private JsonNode? Node(IEnumerable<string> path){JsonNode? n=_root;foreach(string key in path)n=n is JsonArray a?a[int.Parse(key,CultureInfo.InvariantCulture)]:n?[key];return n;}
    public string Value(ApplicationSettingRow row) {
        if(row.Path.Length==3&&row.Path[0]=="profiles"&&row.Path[^1]=="qrErrorCorrection") {
            string level=Node(row.Path)?.GetValue<string>()??"M";return QrProtection.GetValueOrDefault(level,level);
        }
        if(row.Path.Contains("logistics")&&row.Path[^1]=="quantityRule")return "Отбросить дробную часть";
        if(row.Path.Contains("logistics")&&row.Path[^1]=="dateFormat")return "ГГММДД";
        if(row.Path[^1]=="sourceMode")return Node(row.Path)?.GetValue<string>()=="Constant"?"Константа":"Поле";
        if(row.Path[^1]=="qrRandomLength") {
            try {return OfflineQrCode.RandomLength(QrFields?.GetValueOrDefault("QRSiteAddress"),QrFields?.GetValueOrDefault("QRManufacturer"),Build().Application.ErpArticles.OfflineQr).ToString(CultureInfo.InvariantCulture);}
            catch(Exception ex) when(ex is InvalidDataException or JsonException or ArgumentException){return "По артикулу: 27 − сайт − префикс − QRUniqueLength";}
        }
        var value=Node(row.Path);if(row.Map)return (value as JsonObject)?.Count.ToString(CultureInfo.InvariantCulture)??"0";
        if(value is JsonArray list)return string.Join(", ",list.Select(x=>x?.GetValue<string>()??""));
        if(row.Kind is JsonValueKind.True or JsonValueKind.False)return value?.GetValue<bool>()==true?"Да":"Нет";
        return value is null?"":value is JsonValue v&&v.GetValueKind()==JsonValueKind.String?v.GetValue<string>():value.ToJsonString();
    }
    public void Set(ApplicationSettingRow row,string text) {
        if(row.ReadOnly||row.Map)return;
        if(row.Path.Length==3&&row.Path[0]=="profiles"&&row.Path[^1]=="qrErrorCorrection") {
            text=QrProtection.FirstOrDefault(x=>x.Value==text).Key??text;
            if(!QrProtection.ContainsKey(text))throw new InvalidDataException("Выберите L, M, Q или H из списка защиты QR.");
        }
        if(row.Path[^1]=="sourceMode")text=text switch{"Поле"=>"Field","Константа"=>"Constant",_=>throw new InvalidDataException("Выберите Поле или Константа.")};
        JsonNode? value;
        if(row.Kind is JsonValueKind.True or JsonValueKind.False)value=JsonValue.Create(text switch{"Да"=>true,"Нет"=>false,_=>throw new InvalidDataException("Выберите Да или Нет.")});
        else if(row.Kind==JsonValueKind.Number||row.Path[^1]=="palletSide2DbNumber") {
            if(text.Length==0&&row.Path[^1]=="palletSide2DbNumber")value=null;
            else {if(!decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var number))throw new InvalidDataException("Укажите число, десятичный разделитель — точка.");value=JsonValue.Create(number);}
        } else if(row.Kind==JsonValueKind.Array)value=new JsonArray(text.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray());
        else value=text.Length==0&&row.Kind==JsonValueKind.Null?null:JsonValue.Create(text);
        var parent=Node(row.Path[..^1])??throw new InvalidDataException("Параметр удалён.");
        if(parent is JsonArray array)array[int.Parse(row.Path[^1],CultureInfo.InvariantCulture)]=value;else parent[row.Path[^1]]=value;
    }
    public void Add(ApplicationSettingRow row,string key) {
        string[] path=row.Map?row.Path:row.Path[..^1];
        while(Node(path) is not JsonObject || !IsMap(path)){if(path.Length<2)throw new InvalidDataException("Выберите список привязок.");path=path[..^1];}
        if(string.IsNullOrWhiteSpace(key)||key.Length>128||key.Any(char.IsControl))throw new InvalidDataException("Укажите имя привязки до 128 символов.");
        var map=(JsonObject)Node(path)!;if(map.ContainsKey(key))throw new InvalidDataException("Привязка с таким именем уже есть.");
        if(path[^1]=="unitBindings"&&key is not ("Roll" or "Pallet"))throw new InvalidDataException("Выберите Roll или Pallet.");
        map[key]=path[^1] switch {"templates"=>JsonSerializer.SerializeToNode(new ArticleTemplate(),WireJson.Options),"barcodes"=>JsonSerializer.SerializeToNode(new BarcodeBinding{Symbology="Qr"},WireJson.Options),_=>JsonValue.Create("")};
    }
    public void Delete(ApplicationSettingRow row) {
        var path=row.Path;
        while(path.Length>1) {
            if(IsMap(path[..^1])&&Node(path[..^1]) is JsonObject map){map.Remove(path[^1]);return;}
            path=path[..^1];
        }
        throw new InvalidDataException("Удалять можно только добавленные привязки.");
    }
    public void ImportProfile(string name,string json) {
        var value=JsonSerializer.Deserialize<LabelProfile>(json,WireJson.Options)??throw new InvalidDataException("Пустой профиль.");value.Validate();
        ((JsonObject)_root["profiles"]!)[name]=JsonSerializer.SerializeToNode(value,WireJson.Options);
    }
    public void ImportFieldAliases(IReadOnlyDictionary<string,string> values) =>
        _root["application"]!["articleFieldAliases"]=JsonSerializer.SerializeToNode(values,WireJson.Options);
    public void ImportBlowDurations(IReadOnlyDictionary<string,int> values) =>
        _root["application"]!["mxlTemplateBlowAfterSensorMs"]=JsonSerializer.SerializeToNode(values,WireJson.Options);
    public void ImportWindowsMedia(IReadOnlyDictionary<string,WindowsMediaFormat> values) =>
        _root["application"]!["mxlTemplateWindowsMedia"]=JsonSerializer.SerializeToNode(values,WireJson.Options);
    public void ImportDataProfiles(EquipmentOptions options) {
        MxlDataProfiles.Validate(options);
        _root["application"]!["mxlDataProfiles"]=JsonSerializer.SerializeToNode(options.MxlDataProfiles,WireJson.Options);
        _root["application"]!["mxlTemplateProfiles"]=JsonSerializer.SerializeToNode(options.MxlTemplateProfiles,WireJson.Options);
        _root["application"]!["mxlTemplateBlowAfterSensorMs"]=JsonSerializer.SerializeToNode(options.MxlTemplateBlowAfterSensorMs,WireJson.Options);
    }
    public RegisteredApplicationSettings Build() {
        var value=JsonSerializer.Deserialize<RegisteredApplicationSettings>(_root.ToJsonString(),WireJson.Options)??throw new InvalidDataException("Пустые настройки.");
        value.Application.MxlProfiles=((JsonObject)_root["profiles"]!).ToDictionary(p=>p.Key,p=>p.Value?.ToJsonString()??throw new InvalidDataException("Пустой профиль."));return value;
    }
    public IReadOnlyList<ApplicationSettingRow> Rows() {
        var rows=new List<ApplicationSettingRow>();
        foreach(string name in new[]{"localDatabase","remoteDatabase"})Walk(Node([name]),[name],name=="localDatabase"?"Локальная SQL-база":"БД ERP",rows);
        foreach(var pair in (JsonObject)_root["application"]!) {
            if(pair.Key is "connectionString" or "localSqlConnectionString" or "mxlProfiles" or "mxlDataProfiles" or "mxlTemplateProfiles" or "mxlTemplateBlowAfterSensorMs" or "mxlTemplateWindowsMedia" or "articleFieldAliases")continue;
            if(pair.Key is "plcs" or "markers"&&pair.Value is JsonArray a) {
                for(int i=0;i<a.Count;i++)Walk(a[i],["application",pair.Key,i.ToString(CultureInfo.InvariantCulture)],(pair.Key=="plcs"?"ПЛК: ":"Принтер: ")+(a[i]?["id"]?.GetValue<string>()??i.ToString()),rows);
            } else if(pair.Key=="erpArticles"&&pair.Value is JsonObject articles) {
                foreach(var field in articles)
                    Walk(field.Value,["application",pair.Key,field.Key],field.Key is ("tableName" or "rollTemplateColumn" or "palletTemplateColumn")?"БД ERP":"1С и привязки",rows);
            } else Walk(pair.Value,["application",pair.Key],pair.Key switch{"printedRollsTable"=>"БД ERP","batchPolicy"=>"Смена партии и смены","availability"=>"Опрос устройств","applicatorCycle"=>"Цикл аппликатора","erpArticles" or "lineNumber"=>"1С и привязки","logistics"=>"Логистический код",_=>"Общие настройки"},rows);
        }
        foreach(var pair in (JsonObject)_root["profiles"]!)Walk(pair.Value,["profiles",pair.Key],"Профиль MXL: "+pair.Key,rows);
        return rows;
    }
    private void Walk(JsonNode? value,string[] path,string group,List<ApplicationSettingRow> rows) {
        if(value is JsonObject obj) {
            if(IsMap(path))rows.Add(new(path,group,Caption(path[^1]),JsonValueKind.Object,ReadOnly:true,Map:true));
            foreach(var child in obj) {
                if(path.Length==2&&path[0]=="profiles"&&Node(["application","mxlDataProfiles"]) is JsonObject {Count:>0}&&
                    child.Key is "jobBindings" or "computedFields" or "barcodes" or "namedTextFields" or "qrErrorCorrection" or "qrErrorCorrectionField" or "qrQuietZoneModules")continue;
                Walk(child.Value,[..path,child.Key],group,rows);
            }
            return;
        }
        string field=path[^1];var kind=value?.GetValueKind()??JsonValueKind.Null;
        string[]? choices=Choices(path,kind);
        rows.Add(new(path,group,RowCaption(path),kind,Secret:field=="password",ReadOnly:(field is "simulation" or "stationId" or "qrRandomLength" or "qrLength")||(field=="pollMs"&&path.Contains("plcs"))||(path.Contains("logistics")&&field is "codeLength" or "dateFormat" or "quantityRule"),Choices:choices,AllowCustom:field is "numberFormat" or "sourceField" or "dayStart" or "nightStart"||path.Any(p=>p is "unitBindings" or "jobBindings" or "namedTextFields")));
    }
    private static bool IsMap(string[] path)=>path.Length>0&&path[^1] is "unitBindings" or "templates" or "jobBindings" or "barcodes" or "namedTextFields" or "computedFields" or "profiles";
    private string[]? Choices(string[] path,JsonValueKind kind) {
        string field=path[^1];
        if(kind is JsonValueKind.True or JsonValueKind.False)return ["Да","Нет"];
        return field switch {
            "dayStart" or "nightStart"=>Enumerable.Range(0,48).Select(n=>$"{n/2:00}:{n%2*30:00}").ToArray(),
            "timeZoneId"=>["Local",..TimeZoneInfo.GetSystemTimeZones().Select(z=>z.Id)],
            "probeMode"=>["IcmpThenTcp","Icmp","Tcp"],"availabilityMode"=>["Default","IcmpThenTcp","Icmp","Tcp"],
            "authentication"=>["SqlPassword","Windows"],"sourceMode"=>["Поле","Константа"],
            "sourceField"=>ArticleFields.All.Select(f=>f.Name).Concat(["UnitNumber","UNIT_NUMBER","BATCH","ROLL_COUNT","Количество","ПлощадьРулона","КодЗавода","ИдентификаторGCP","ДатаОкончанияХранения","ЕдиницаИзмерения","КодТовара"]).Prepend("").Distinct(StringComparer.Ordinal).ToArray(),"protocol"=>["S7"],"cpu"=>["S71200","S71500"],"transport"=>["Tcp","WindowsDriver","Ftp"],
            "windowsDpi" or "dpi"=>["203","300","406"],"language"=>["Fingerprint","ZSim","WindowsDriver"],"rotation"=>["0","90","180","270"],"symbology"=>["Qr","Ean13","Code128"],
            "pictureDpi"=>["72","96","120","144","192","203","300","406","600","1200"],
            "qrErrorCorrection" when path.Length==3&&path[0]=="profiles"=>QrProtection.Values.ToArray(),
            "role"=>Enum.GetNames<PlcRole>(),"id" when path.Contains("markers")=>Enum.GetNames<MarkerId>(),
            "applicatorPlcId"=>((JsonArray)_root["application"]!["plcs"]!).Select(p=>p!["id"]!.GetValue<string>()).ToArray(),
            "windowsPrinterName"=>["",..PrinterNames],"encoding"=>["utf-8","us-ascii","windows-1251","cp866","utf-16"],
            "numberFormat"=>Enumerable.Range(1,12).Select(n=>"D"+n).ToArray(),
            "mxlProfileFile" or "rollProfile" or "palletProfile"=>["",..ProfileNames],
            "templateFile" or "rollMxl" or "palletMxl"=>["",..TemplateNames],_=>null
        };
    }
    private static string RowCaption(string[] path) {
        if(path.Contains("batchPolicy")&&path[^1]=="enabled")return "Обязательное подтверждение партии для каждой смены";
        if(path.Contains("availability")&&path[^1]=="enabled")return "Постоянно проверять доступность устройств";
        if(path.Contains("logistics")) {
            if(path[^1]=="enabled")return "Формировать логистический код для поддона";
            if(path[^1] is "sourceMode" or "sourceField" or "constantValue")return Caption(path[^2])+" · "+Caption(path[^1]);
        }
        for(int i=0;i<path.Length-2;i++)if(IsMap(path[..(i+1)]))return path[i+1]+" · "+Caption(path[^1]);
        return Caption(path[^1]);
    }
    private static string Caption(string name)=>Names.GetValueOrDefault(name,name);
    private static readonly Dictionary<string,string> Names=new(StringComparer.Ordinal) {
        ["qrErrorCorrection"]="Защита QR от повреждений",
        ["qrQuietZoneModules"]="Отступ QR, модулей",
        ["qrErrorCorrectionField"]="Поле 1С для защиты QR (пусто — постоянный уровень)",
        ["dayStart"]="Начало дневной смены, ЧЧ:ММ",["nightStart"]="Начало ночной смены, ЧЧ:ММ",["timeZoneId"]="Часовой пояс линии (Local — системный)",["allowOfflineBatchEntry"]="Разрешить ручной ввод партии без 1С",
        ["probeMode"]="Проверка сети (ICMP с резервом TCP / ICMP / TCP)",["availabilityMode"]="Проверка сети устройства (Default — общая)",["pollIntervalMs"]="Интервал проверки сети, мс",["timeoutMs"]="Ожидание проверки сети, мс",["expiryMs"]="Срок актуальности проверки сети, мс",
        ["dateFormat"]="Формат дат (фиксированный)",["quantityRule"]="Дробное количество (фиксированное правило)",["codeLength"]="Длина логистического кода (фиксированная)",["captionPattern"]="Формат подписи под кодом",
        ["sourceMode"]="Источник",["sourceField"]="Имя поля",["constantValue"]="Постоянное значение",
        ["plantCode"]="Код завода (3)",["productionDate"]="Дата производства (6)",["batchNumber"]="Номер партии (5)",["batchOrdinal"]="Номер в партии (3)",["gcp"]="Идентификатор GCP (9)",["expiryDate"]="Дата окончания хранения (6)",["quantity"]="Количество (7)",["unitCode"]="Единица измерения (3)",["productCode"]="Код товара (6)",
        ["server"]="Сервер",["database"]="База данных",["authentication"]="Авторизация",["login"]="Логин",["password"]="Пароль",["additionalParameters"]="Дополнительные параметры",["printedRollsTable"]="Таблица напечатанных рулонов",
        ["serviceFileLoggingEnabled"]="Файловый журнал службы",["simulation"]="Имитация (в рабочей версии отключена)",["pipeName"]="Канал связи интерфейса",["operatorGroup"]="Группа операторов Windows",["stationId"]="StationId существующей базы",["lineNumber"]="Номер линии",["initialProductCode"]="Артикул при запуске",["templatesDirectory"]="Базовая папка макетов",["rollTemplatesDirectory"]="Каталог макетов рулонов",["palletTemplatesDirectory"]="Каталог макетов поддонов",
        ["syncPollMs"]="Период синхронизации, мс",["syncBatchSize"]="Пакет синхронизации, записей",["remoteOperationTimeoutMs"]="Ожидание удалённой БД, мс",["cacheRefreshMs"]="Обновление справочника, мс",["cacheMaxAgeHours"]="Срок кэша, ч",["cacheUnitLimitPerProduct"]="Изделий на артикул в кэше",["offlineProductCodes"]="Автономные артикулы через запятую",["readLabelFields"]="Читать поля этикетки из БД",
        ["printedTimeoutMs"]="Ожидание печати, мс",["prepareAckTimeoutMs"]="Ожидание разрешения печати, мс",["applyRequestTimeoutMs"]="Ожидание запроса нанесения, мс",["applyTimeoutMs"]="Ожидание нанесения, мс",
        ["id"]="Идентификатор",["role"]="Назначение",["endpointUrl"]="Адрес S7 (s7://IP:порт)",["protocol"]="Протокол",["pollMs"]="Период опроса, мс",["ioTimeoutMs"]="Ожидание обмена, мс",["connectTimeoutMs"]="Ожидание соединения, мс",["snapshotAttempts"]="Попыток согласованного чтения",["heartbeatTimeoutMs"]="Контроль heartbeat, мс",["sequenceEpoch"]="Идентификатор последовательности линии",["numberFormat"]="Формат номера изделия",["cpu"]="Модель CPU",["rack"]="Стойка",["slot"]="Слот",["dbNumber"]="Номер DB",["palletSide2DbNumber"]="DB второй стороны поддона",
        ["cpuRunCodes"]="Коды ЦПУ RUN",["cpuStopCodes"]="Коды ЦПУ STOP",["cpuStartupCodes"]="Коды ЦПУ STARTUP",
        ["applicatorPlcId"]="ПЛК аппликатора",["host"]="IP принтера",["transport"]="Способ печати",["windowsPrinterName"]="Очередь печати Windows",["windowsDpi"]="Разрешение Windows, DPI",["port"]="Порт принтера",["remotePath"]="Путь FTP",["userEnvironment"]="Переменная Windows с логином FTP",["passwordEnvironment"]="Переменная Windows с паролем FTP",["templateFile"]="Макет",["mxlProfileFile"]="Профиль MXL",["encoding"]="Кодировка",["sendTimeoutMs"]="Ожидание отправки, мс",["maxPrintAttempts"]="Попыток печати",["printRetryDelayMs"]="Задержка повторной печати, мс",
        ["blowLeadMs"]="Поддув до печати, мс",["printTimeoutMs"]="Предельное время печати, мс",["labelArrivalTimeoutMs"]="Ожидание этикетки после печати, мс",["forwardTimeoutMs"]="Ход вперёд, мс",["returnTimeoutMs"]="Возврат, мс",["labelReleaseDelayMs"]="Задержка отпускания этикетки, мс",
        ["enabled"]="Использовать 1С",["tableName"]="Таблица 1С",["rollTemplateColumn"]="Колонка макета рулона",["palletTemplateColumn"]="Колонка макета поддона",["offlineQr"]="Автономный QR",["qrAlphabet"]="Алфавит QR (порядок символов)",["qrUniqueLength"]="Длина кода времени QRUniqueLength",["qrLength"]="Общая длина QR (фиксированная)",["qrRandomLength"]="Длина случайной части (расчёт по артикулу)",["qrPattern"]="Формат онлайн QR",["unitBindings"]="Поля номера изделия",["templates"]="Привязки макетов 1С",["rollMxl"]="Макет рулона",["rollProfile"]="Профиль рулона",["palletMxl"]="Макет поддона",["palletProfile"]="Профиль поддона",
        ["widthMm"]="Ширина, мм",["heightMm"]="Высота, мм",["marginMm"]="Поля, мм",["dpi"]="Разрешение, DPI",["pictureDpi"]="Исходные рисунки MXL: реальный размер, DPI",["language"]="Язык принтера",["rotation"]="Поворот, °",["allowFontSubstitution"]="Замена недоступных шрифтов",["minimumFontPoints"]="Минимальный кегль, pt",["jobBindings"]="Подстановка данных задания",["barcodes"]="Штрихкоды",["namedTextFields"]="Именованные поля",["useCellBounds"]="Использовать границы объединённой ячейки",["symbology"]="Тип штрихкода",["field"]="Поле данных"
    };
}
