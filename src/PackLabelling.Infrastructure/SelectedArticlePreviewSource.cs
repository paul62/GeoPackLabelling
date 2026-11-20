using System.Globalization;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class SelectedArticlePreviewSource(IArticleStore local,IErpArticleSource remote,RuntimeState state,EquipmentOptions options,string root) : IArticlePreviewSource {
    public async Task<ArticlePreviewData> ReadAsync(MarkerId marker,string? code,PreviewArticleSource source,CancellationToken ct,string? previewTemplate=null,string? ekn=null)=>
        (await ReadDataAsync(marker,code,source,ct,previewTemplate,ekn)).Data;

    public async Task<LabelPreviewImage?> ReadSelectedTemplateAsync(MarkerId marker,ProductData product,CancellationToken ct) {
        var (data,template)=await ReadDataAsync(marker,null,PreviewArticleSource.Local,ct,ekn:product.Code,selected:product);
        if(!Path.GetExtension(template).Equals(".mxl",StringComparison.OrdinalIgnoreCase))return null;
        string directory=TemplateStorage.Resolve(options,root)+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(directory,MxlDataProfiles.TemplateKey(template)));
        if(!path.StartsWith(directory,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Макет вне каталога.");
        await using var stream=File.OpenRead(path);
        if(stream.Length is <1 or >5*1024*1024)throw new InvalidDataException("Размер MXL вне допустимого диапазона.");
        byte[] bytes=new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes,ct);
        var rendered=PackLabelling.Labels.ArticleMxlPreview.Render(bytes,data,ct,blankMissing:true);
        var image=rendered.Image;
        if(image.Png.Length>LabelIdentity.MaximumPngBytes)throw new InvalidDataException("Изображение слишком большое.");
        return new(new(Guid.NewGuid(),marker,"",product.Code,"",0,DateTimeOffset.UtcNow,image.Raster.Width,image.Raster.Height,
            rendered.Dpi,rendered.Rotation,"MXL",[],"",LabelIdentity.Hash(image.Png)),image.Png);
    }

    private async Task<(ArticlePreviewData Data,string Template)> ReadDataAsync(MarkerId marker,string? code,PreviewArticleSource source,CancellationToken ct,string? previewTemplate=null,string? ekn=null,ProductData? selected=null) {
        if(!Enum.IsDefined(marker))throw new ArgumentException("Неизвестный маркиратор.");
        ArticleRecord article;
        if(source==PreviewArticleSource.Local) {
            if(ekn is not null) {
                ArticleProductionRepository.RequireStoredEkn(ekn);
                article=await local.ReadArticleByEknAsync(ekn,ct)??throw new InvalidDataException("Артикул с таким EKN отсутствует в локальной базе.");
                if(article.Ekn!=ekn)throw new InvalidDataException("Локальная база вернула другой EKN.");
            } else {
                ArticleProductionRepository.RequireStoredEkn(code??"");
                article=await local.ReadArticleAsync(code!,ct)??throw new InvalidDataException("Артикул отсутствует в локальной базе.");
                if(article.Code!=code)throw new InvalidDataException("Локальная база вернула другой артикул.");
            }
        } else if(source==PreviewArticleSource.ErpCurrent) {
            if(!options.ErpArticles.Enabled||string.IsNullOrWhiteSpace(options.ConnectionString))throw new InvalidDataException("Подключение к ERP не настроено.");
            article=await (remote as ICurrentErpArticleSource??throw new InvalidOperationException("Источник не поддерживает чтение текущей продукции ERP.")).ReadCurrentArticleAsync(ct)
                ??throw new InvalidDataException("В ERP нет текущей продукции. Создайте или смените партию в 1С либо выберите локальный артикул.");
            ArticleProductionRepository.RequireEkn(article.Ekn??"");
        } else throw new ArgumentException("Неизвестный источник артикула.");
        bool templateKnown=true;
        if(!string.IsNullOrWhiteSpace(previewTemplate)) {
            if(previewTemplate.Length>260||previewTemplate.Any(char.IsControl))throw new InvalidDataException("Некорректное имя макета для просмотра.");
            bool Same(string file)=>!string.IsNullOrWhiteSpace(file)&&string.Equals(Path.GetFileName(file.Replace('\\','/')),Path.GetFileName(previewTemplate.Replace('\\','/')),StringComparison.OrdinalIgnoreCase);
            var candidates=new HashSet<MarkerId>();
            void Add(ArticleTemplate mapped){if(Same(mapped.RollMxl))candidates.Add(MarkerId.Roll);if(Same(mapped.PalletMxl))candidates.Add(MarkerId.PalletSide1);}
            if(article.Value("LabelTemplate") is {} name&&options.ErpArticles.Templates.TryGetValue(name,out var assigned))Add(assigned);
            if(candidates.Count==0) {
                foreach(var configuredMarker in options.Markers.Where(m=>Same(m.TemplateFile)))candidates.Add(configuredMarker.Id==MarkerId.Roll?MarkerId.Roll:MarkerId.PalletSide1);
                foreach(var mapped in options.ErpArticles.Templates.Values)Add(mapped);
            }
            if(candidates.Count>1)throw new InvalidDataException("Макет назначен и рулону, и поддону. Разделите назначения файлов для автоматического выбора данных.");
            if(candidates.Count==1)marker=candidates.Single();else templateKnown=false;
        }
        var product=selected??article.Product(requireBatch:false);var snapshot=state.Snapshot();
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var pair in article.Fields)if(pair.Value is not null)fields[pair.Key]=pair.Value;
        fields.TryAdd("ProductCode",product.Code);
        foreach(var pair in article.LocalFields)if(!pair.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)&&!article.Fields.ContainsKey(pair.Key))fields[pair.Key]=pair.Value;
        var unit=marker==MarkerId.Roll?snapshot.Roll:snapshot.Pallet;
        // ERP's current row can differ from the production snapshot even if its
        // code/batch match. Never graft an old unit's fields onto that row.
        if(selected is not null||source!=PreviewArticleSource.Local||unit?.Product!=product||snapshot.Product!=product||
            unit.LabelFields is not {} same||article.Fields.Any(p=>p.Value is not null&&same.GetValueOrDefault(p.Key)!=p.Value)||
            article.LocalFields.Any(p=>!p.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)&&!article.Fields.ContainsKey(p.Key)&&same.GetValueOrDefault(p.Key)!=p.Value))unit=null;
        if(unit?.LabelFields is {} frozen)foreach(var pair in frozen)fields[pair.Key]=pair.Value;
        fields["PRODUCT_CODE"]=product.Code;fields["PRODUCT_NAME"]=product.Name;
        if(product.BatchDate!=DateOnly.MinValue) {
            fields["BATCH"]=product.Batch;
            fields["BATCH_DATE"]=product.BatchDate.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture);
            fields["BATCH_DATE_SHORT"]=product.BatchDate.ToString("dd.MM.yy",CultureInfo.InvariantCulture);
        }
        if(unit is not null) {
            fields["UNIT_NUMBER"]=unit.Number;fields["UnitNumber"]=unit.Number;fields["UnitKind"]=unit.Kind.ToString();
            fields["LENGTH_M"]=unit.LengthMetres.ToString("0.###",CultureInfo.InvariantCulture);fields["ROLL_COUNT"]=unit.RollCount.ToString(CultureInfo.InvariantCulture);
        }
        var configured=options.Markers.SingleOrDefault(m=>m.Id==marker)??throw new InvalidDataException("Маркиратор не настроен.");
        string profileFile=configured.MxlProfileFile;
        string templateFile=configured.TemplateFile;
        if(article.Value("LabelTemplate") is {Length:>0} template) {
            if(!options.ErpArticles.Templates.TryGetValue(template,out var mapped))throw new InvalidDataException("Нет привязки макета артикула LabelTemplate: "+template);
            profileFile=marker==MarkerId.Roll?mapped.RollProfile:mapped.PalletProfile;
            templateFile=marker==MarkerId.Roll?mapped.RollMxl:mapped.PalletMxl;
        }
        string? json=null;var warnings=new List<string>();
        if(!string.IsNullOrWhiteSpace(profileFile)) {
            if(options.MxlProfiles.TryGetValue(profileFile,out var stored))json=stored;
            else {
                string directory=TemplateStorage.Resolve(options,root)+Path.DirectorySeparatorChar;
                string path=Path.GetFullPath(Path.Combine(directory,profileFile));
                if(!path.StartsWith(directory,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Профиль выходит за каталог макетов.");
                if(File.Exists(path)) {
                    await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(stream.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
                    using var reader=new StreamReader(stream);json=await reader.ReadToEndAsync(ct);
                }
            }
        }
        if(json is not null&&System.Text.Encoding.UTF8.GetByteCount(json)>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
        if(json is not null&&Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase)&&
            (options.MxlDataProfiles.Count>0||options.MxlTemplateProfiles.Count>0)) {
            string name=MxlDataProfiles.Assigned(options,templateFile)??throw new InvalidDataException("Макету «"+templateFile+"» не назначен профиль замены данных.");
            if(!options.MxlDataProfiles.TryGetValue(name,out var substitutions))throw new InvalidDataException("Профиль замены данных не найден: "+name);
            var printing=System.Text.Json.JsonSerializer.Deserialize<PackLabelling.Labels.LabelProfile>(json,new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
            var dataProfile=PackLabelling.Labels.MxlDataProfile.Read(substitutions);dataProfile.Validate();
            json=System.Text.Json.JsonSerializer.Serialize(dataProfile.Apply(printing,allowOverrides:true));
        }
        var boundTargets=json is null?new HashSet<string>(StringComparer.Ordinal):
            (System.Text.Json.JsonSerializer.Deserialize<PackLabelling.Labels.LabelProfile>(json,new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})
                ??throw new InvalidDataException("Пустой профиль MXL.")).JobBindings.Keys.ToHashSet(StringComparer.Ordinal);
        // Convenience aliases are fallback values, never an explicit ERP/local
        // value. Do not create a conflict with a configured profile binding.
        void Alias(string name,string source){if(!boundTargets.Contains(name)&&!fields.ContainsKey(name)&&fields.TryGetValue(source,out var value))fields[name]=value;}
        Alias("Номенклатура","PRODUCT_NAME");Alias("НормативныйДокумент","Standart");Alias("РазмерРулона","RollDimensions");Alias("Масса1квм","Mass1sqm");
        Alias("НомерПартии","BATCH");Alias("ДатаВыпускаБезВека","BATCH_DATE_SHORT");Alias("ДатаВыпуска","BATCH_DATE");
        Alias("EAN13",marker==MarkerId.Roll?"EANCodeSingle":"EANCodeGroup");
        QrRules.BindVariablePart(fields);
        if(fields.Count>128||fields.Any(p=>p.Value.Length>2048)||fields.Values.Sum(v=>v.Length)>65536)
            throw new InvalidDataException("Данные артикула превышают размер, допустимый для макета.");
        if(json is null)warnings.Add("Профиль маркиратора не найден. Используются размеры исходного просмотра и стандартные имена полей.");
        if(!templateKnown)warnings.Add("Открытый файл не найден в назначениях макетов. Используется контекст данных по умолчанию: "+marker+".");
        if(unit is null)warnings.Add("Нет данных текущего изделия. Номер изделия и новые QR/логистические коды для просмотра не создаются.");
        return (new(product,marker,fields,json,warnings.ToArray(),source),templateFile);
    }
}
