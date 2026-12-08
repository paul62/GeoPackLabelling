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
            if(!options.ErpArticles.Enabled||string.IsNullOrWhiteSpace(options.ConnectionString))throw new InvalidDataException("Подключение к 1С не настроено.");
            article=await (remote as ICurrentErpArticleSource??throw new InvalidOperationException("Источник не поддерживает чтение текущей продукции 1С.")).ReadCurrentArticleAsync(ct)
                ??throw new InvalidDataException("В 1С нет текущей продукции. Создайте или смените партию в 1С либо выберите локальный артикул.");
            ArticleProductionRepository.RequireEkn(article.Ekn??"");
        } else throw new ArgumentException("Неизвестный источник артикула.");
        bool templateKnown=true;
        if(!string.IsNullOrWhiteSpace(previewTemplate)) {
            if(previewTemplate.Length>260||previewTemplate.Any(char.IsControl))throw new InvalidDataException("Некорректное имя макета для просмотра.");
            previewTemplate=MxlDataProfiles.TemplateKey(previewTemplate);
            if(ArticleTemplateCatalog.IsFor(previewTemplate,MarkerId.Roll))marker=MarkerId.Roll;
            else if(ArticleTemplateCatalog.IsFor(previewTemplate,MarkerId.PalletSide1))marker=marker==MarkerId.PalletSide2?marker:MarkerId.PalletSide1;
            else {
            bool Same(string file)=>!string.IsNullOrWhiteSpace(file)&&string.Equals(Path.GetFileName(file.Replace('\\','/')),Path.GetFileName(previewTemplate.Replace('\\','/')),StringComparison.OrdinalIgnoreCase);
            var candidates=new HashSet<MarkerId>();
            void Add(ArticleTemplate mapped){if(Same(mapped.RollMxl))candidates.Add(MarkerId.Roll);if(Same(mapped.PalletMxl))candidates.Add(MarkerId.PalletSide1);}
            if(article.Value("LabelTemplate") is {} name&&options.ErpArticles.Templates.TryGetValue(name,out var assigned))Add(assigned);
            var articleLayouts=ManualArticles.Templates(article.LocalFields);
            if(Same(articleLayouts.RollMxl??"")||Same(articleLayouts.AutoRollMxl??""))candidates.Add(MarkerId.Roll);
            if(Same(articleLayouts.PalletMxl??"")||Same(articleLayouts.AutoPalletMxl??""))candidates.Add(MarkerId.PalletSide1);
            if(candidates.Count==0) {
                foreach(var configuredMarker in options.Markers.Where(m=>Same(m.TemplateFile)))candidates.Add(configuredMarker.Id==MarkerId.Roll?MarkerId.Roll:MarkerId.PalletSide1);
                foreach(var mapped in options.ErpArticles.Templates.Values)Add(mapped);
            }
            if(candidates.Count>1)throw new InvalidDataException("Макет назначен и рулону, и поддону. Разделите назначения файлов для автоматического выбора данных.");
            if(candidates.Count==1){
                var candidate=candidates.Single();
                if(candidate==MarkerId.Roll||marker==MarkerId.Roll)marker=candidate;
            } else templateKnown=false;
            }
        }
        var configured=options.Markers.SingleOrDefault(m=>m.Id==marker)??throw new InvalidDataException("Маркиратор не настроен.");
        var picks=ManualArticles.Templates(article.LocalFields);
        bool localMode=source==PreviewArticleSource.Local&&state.ActiveManualTemplate(marker,article.Code) is not null;
        var (chosen,profileName)=picks.For(marker,localMode);
        string directory=TemplateStorage.Resolve(options,root);
        string templateFile,profileFile;
        try {
            var erp=ArticleTemplateCatalog.ErpTemplate(options,marker,article.Value("LabelTemplate"),article.Value("PalletLabelTemplate"));
            (templateFile,profileFile)=ArticleTemplateCatalog.Resolve(options,configured,erp,
                localMode?chosen:null,localMode?null:chosen,directory);
        } catch(InvalidDataException) when(!string.IsNullOrWhiteSpace(previewTemplate)) {
            (templateFile,profileFile)=("","");
        }
        bool otherTemplate=!string.IsNullOrWhiteSpace(previewTemplate)&&(!templateKnown||!SameTemplate(templateFile,previewTemplate));
        if(otherTemplate) {
            var (alternate,alternateProfile)=picks.For(marker,!localMode);
            if(templateKnown&&alternate is not null&&SameTemplate(alternate,previewTemplate!)){
                (templateFile,profileFile)=ArticleTemplateCatalog.Resolve(options,configured,null,alternate,directory:directory);
                profileName=alternateProfile;
            } else {
                templateFile=previewTemplate!;
                profileFile="";
                profileName=null;
            }
        }
        var snapshot=state.Snapshot();
        var unit=marker==MarkerId.Roll?snapshot.Roll:snapshot.Pallet;
        // The catalogue can return a different batch for the same EKN. The current
        // label must use the batch and fields frozen for its archived print job.
        bool currentPrint=selected is null&&source==PreviewArticleSource.Local&&!otherTemplate&&
            unit is not null&&unit.Product==snapshot.Product&&unit.Product.Code==article.Code&&
            snapshot.Previews?.Any(p=>p.Marker==marker&&p.PngSha256 is not null&&p.UnitSha256==LabelIdentity.UnitHash(unit))==true;
        var product=currentPrint?unit!.Product:selected??article.Product(requireBatch:false);
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        if(!currentPrint) {
            foreach(var pair in article.Fields)if(pair.Value is not null)fields[pair.Key]=pair.Value;
            fields.TryAdd("ProductCode",product.Code);
            foreach(var pair in article.LocalFields)if(!pair.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)&&!article.Fields.ContainsKey(pair.Key))fields[pair.Key]=pair.Value;
            // ERP's current row can differ from the production snapshot even if its code and batch match.
            if(selected is not null||source!=PreviewArticleSource.Local||unit?.Product!=product||snapshot.Product!=product||
                unit.LabelFields is not {} same||article.Fields.Any(p=>p.Value is not null&&same.GetValueOrDefault(p.Key)!=p.Value)||
                article.LocalFields.Any(p=>!p.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)&&!article.Fields.ContainsKey(p.Key)&&same.GetValueOrDefault(p.Key)!=p.Value))unit=null;
        }
        if(unit?.LabelFields is {} frozen)foreach(var pair in frozen)if(!pair.Key.StartsWith("__packlabelling_",StringComparison.Ordinal))fields[pair.Key]=pair.Value;
        fields.TryAdd("ProductCode",product.Code);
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
        if(templateKnown&&!string.IsNullOrWhiteSpace(templateFile))
            profileName??=MxlDataProfiles.Assigned(options,templateFile);
        var templateProfile=Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase)
            ?MxlProfileFiles.ReadForKind(directory,marker):null;
        if(templateProfile is not null)profileName=templateProfile.Data is null?null:templateProfile.Name;
        var warnings=new List<string>();
        string? json=options.MxlProfiles.GetValueOrDefault(profileFile);
        if(json is null&&!string.IsNullOrEmpty(profileFile)) {
            string path=ArticleTemplateCatalog.Inside(options,root,profileFile);
            if(File.Exists(path)) {
                await using var stream=File.OpenRead(path);
                if(stream.Length>65536)throw new InvalidDataException("Профиль превышает 64 КБ.");
                using var reader=new StreamReader(stream);
                json=await reader.ReadToEndAsync(ct);
            }
        }
        if(json is not null&&System.Text.Encoding.UTF8.GetByteCount(json)>65536)
            throw new InvalidDataException("Профиль превышает 64 КБ.");
        if(Path.GetExtension(templateFile).Equals(".mxl",StringComparison.OrdinalIgnoreCase)) {
            PackLabelling.Labels.LabelProfile? printing=null;
            if(json is not null)printing=System.Text.Json.JsonSerializer.Deserialize<PackLabelling.Labels.LabelProfile>(
                json,new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true});
            else if(selected is not null||profileName is not null||templateProfile is not null) {
                var file=new FileInfo(ArticleTemplateCatalog.Inside(options,root,templateFile));
                if(file.Exists) {
                    if(file.Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
                    var bytes=await File.ReadAllBytesAsync(file.FullName,ct);
                    var document=PackLabelling.Labels.MxlDocument.Load(bytes);
                    printing=PackLabelling.Labels.MxlFilePreview.ProfileFor(document);
                    if(configured.Transport=="WindowsDriver")printing.Dpi=configured.WindowsDpi;
                }
            }
            if(printing is not null)json=System.Text.Json.JsonSerializer.Serialize(
                MxlProfileFiles.Apply(options,directory,marker,templateFile,profileName,printing));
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
        return (new(product,marker,fields,json,warnings.ToArray(),source,templateFile,profileName),templateFile);
    }
    private static bool SameTemplate(string a,string b)=>
        string.Equals(a.Replace('\\','/'),b.Replace('\\','/'),StringComparison.OrdinalIgnoreCase);
}
