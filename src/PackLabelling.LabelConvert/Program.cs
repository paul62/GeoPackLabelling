using System.Text.Json;
using PackLabelling.Labels;

// Keep diagnostics, redirected output and stderr independent of the Windows OEM code page.
Console.OutputEncoding=new System.Text.UTF8Encoding(false);

var json=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,WriteIndented=true};
try {
    if(args.Length==0 || args.Contains("--help")) {
        Console.WriteLine("MXL -> PM43. Сохранение файлов; подключения к принтеру нет.\n"+
            "  inspect --input file.mxl --profile profile.json\n"+
            "  preview --input file.mxl --out output-name\n"+
            "  convert --input file.mxl --profile profile.json --data values.json --dpi 203|300|406 --language Fingerprint|ZSim --out output-name [--allow-font-substitution]\n"+
            "Dpi и Language можно сохранить в профиле после проверки реального принтера. Существующие выходные файлы не перезаписываются.");
        return 0;
    }
    string command=args[0];if(command is not ("inspect" or "convert" or "preview"))throw new ArgumentException("Команда должна быть inspect, preview или convert.");
    var options=new Dictionary<string,string>(StringComparer.Ordinal);
    for(int i=1;i<args.Length;i++) {
        string key=args[i];
        if(key=="--allow-font-substitution"){options.Add(key,"true");continue;}
        if(key is not ("--input" or "--profile" or "--data" or "--dpi" or "--language" or "--out") || i+1>=args.Length)
            throw new ArgumentException("Неизвестный или незаполненный параметр: "+key);
        options.Add(key,args[++i]);
    }
    string Required(string key)=>options.TryGetValue(key,out var v) && !string.IsNullOrWhiteSpace(v)?v:throw new ArgumentException("Укажите "+key);
    byte[] bytes=await ReadSmall(Required("--input"),5*1024*1024);
    if(command=="preview") {
        string previewOutput=Path.GetFullPath(Required("--out"));
        if(File.Exists(previewOutput+".png")||File.Exists(previewOutput+".report.json"))throw new IOException("Выходной файл уже существует.");
        var previewResult=MxlFilePreview.Render(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(previewOutput)!);
        await WriteNew(previewOutput+".png",previewResult.Png);
        string previewReport=JsonSerializer.Serialize(new{previewResult.Raster.Width,previewResult.Raster.Height,previewResult.Warnings,SourceSha256=System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))},json);
        await WriteNew(previewOutput+".report.json",System.Text.Encoding.UTF8.GetBytes(previewReport));Console.WriteLine(previewReport);return 0;
    }
    var document=MxlDocument.Load(bytes);
    var profile=JsonSerializer.Deserialize<LabelProfile>(await ReadSmall(Required("--profile"),65536),json)??throw new InvalidDataException("Пустой профиль.");
    if(command=="inspect") {
        profile.ValidateNames(document);
        Console.WriteLine(JsonSerializer.Serialize(new{Rows=document.RowCount,Columns=document.ColumnCount,
            Images=document.Pictures.Count,Drawings=document.Drawings.Count,
            SourceWidthMm=document.WidthQuarterPoints*25.4/288,SourceHeightMm=document.HeightQuarterPoints*25.4/288,
            RequiredFields=profile.RequiredFields(document),Fonts=document.Fonts.Select(f=>f.Family).Distinct(),
            NamedItems=document.NamedItems},json));
        return 0;
    }
    if(options.TryGetValue("--dpi",out string? dpi))profile.Dpi=int.Parse(dpi,System.Globalization.CultureInfo.InvariantCulture);
    if(options.TryGetValue("--language",out string? language))profile.Language=language;
    if(options.ContainsKey("--allow-font-substitution"))profile.AllowFontSubstitution=true;
    var values=JsonSerializer.Deserialize<Dictionary<string,string>>(await ReadSmall(Required("--data"),65536),json)??throw new InvalidDataException("Пустые данные.");
    string output=Path.GetFullPath(Required("--out"));
    foreach(string extension in new[]{".prn",".png",".report.json"})if(File.Exists(output+extension))throw new IOException("Файл уже существует: "+output+extension);
    var result=new MxlConverter().Convert(document,profile,values);
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    await WriteNew(output+".prn",result.Prn);await WriteNew(output+".png",result.Png);
    string report=JsonSerializer.Serialize(new{SourceSha256=System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
        profile.Dpi,profile.Language,profile.WidthMm,profile.HeightMm,profile.Rotation,
        result.Raster.Width,result.Raster.Height,result.Scale,result.Warnings,PrnBytes=result.Prn.Length},json);
    await WriteNew(output+".report.json",System.Text.Encoding.UTF8.GetBytes(report));
    Console.WriteLine(report);Console.WriteLine(output+".prn\n"+output+".png");return 0;
} catch(Exception ex) {
    Console.Error.WriteLine("Ошибка преобразования: "+ex.Message);return 1;
}

static async Task<byte[]> ReadSmall(string path,int limit) {
    await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
    if(stream.Length>limit)throw new InvalidDataException("Файл слишком большой: "+path);
    byte[] result=new byte[stream.Length];await stream.ReadExactlyAsync(result);return result;
}
static async Task WriteNew(string path,byte[] content) {
    await using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);await stream.WriteAsync(content);
}
