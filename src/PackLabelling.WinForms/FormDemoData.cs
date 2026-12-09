using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

// In-memory UI fixture. No transport, file configuration, database or hardware access.
internal sealed class FormDemoData {
    private readonly object _gate=new();
    private long _revision=1,_settingsRevision=1;
    private bool _rollEnabled=true,_palletSide1Enabled=true,_palletSide2Enabled=true;
    private bool PalletEnabled=>_palletSide1Enabled||_palletSide2Enabled;
    private ProductData _product=new("000001","Тестовый материал · TEST-001","526",new(2026,10,20));
    private UnitData _roll,_pallet;
    private readonly MarkerView[] _markers=[new(MarkerId.Roll,"Рулон","", "ГОТОВ","Тестовый принтер","Тестовый аппликатор",false,false,null),
        new(MarkerId.PalletSide1,"Поддон 1","Сторона 1","ГОТОВ","Тестовый принтер","Тестовый аппликатор",false,false,null),
        new(MarkerId.PalletSide2,"Поддон 2","Сторона 2","ГОТОВ","Тестовый принтер","Тестовый аппликатор",false,false,null)];
    private readonly List<JournalEntry> _journal=[];
    private readonly List<PrintHistoryRow> _history=[];
    private readonly Dictionary<Guid,LabelPreviewImage> _images=[];
    private readonly Dictionary<MarkerId,LabelPreviewInfo> _previews=[];
    private readonly PlcView[] _plcs;
    private readonly Guid _traceSession=Guid.NewGuid();
    private readonly PlcTraceEntry[] _trace;
    private readonly ApplicatorAlarmView[] _applicatorAlarms=[
        new(MarkerId.Roll,true),new(MarkerId.PalletSide1,true,10,"Тайм-аут возврата в начальное положение"),new(MarkerId.PalletSide2,true)];
    private readonly ApplicatorJournalView _applicatorJournal=new(
        [new(3,DateTimeOffset.UtcNow,MarkerId.PalletSide1,"Возникла","10 · Тайм-аут возврата в начальное положение")],
        [new(2,DateTimeOffset.UtcNow,MarkerId.PalletSide1,"Цикл ПЛК","Возврат"),
            new(1,DateTimeOffset.UtcNow,MarkerId.Roll,"Готово","034827 — нанесение подтверждено")]);
    private readonly PlcServiceIoView[] _io;
    private EquipmentConnectionSettings _settings;
    internal static readonly string[] ArticleColumns=["LabelTemplate","PalletLabelTemplate","QREnabled","QRSiteAddress","QRManufacturer","EANCodeSingle","EANCodeGroup","SinglePackQuantity","GroupPackQuantity","ProductCode","ProductEKN","ProductCategory","ProductMark","ProductType","Standart","StandartNotify","RollDimensions","ProductMaterial","Mass1sqm","PalletNotify","ProductCategoryEN","ProductMarkEN","ProductTypeEN","StandartEN","StandartNotifyEN","ProductMaterialEN","PalletNotifyEN","ExpDate","ExpDateEN","QRErrorCorrection","cached_utc","local_fields"];
    private readonly List<string?[]> _articles=Enumerable.Range(1,235).Select(ArticleRow).ToList();
    private readonly List<BatchTableRow> _addedBatches=[];
    public FormDemoData() {
        _roll=new(UnitKind.Roll,"034827",_product,850,1);_pallet=new(UnitKind.Pallet,"001527",_product,0,24);
        var roles=new[]{("roll-line",PlcRole.RollLine),("pallet-line",PlcRole.PalletLine),("roll-app",PlcRole.RollApplicator),("pallet-app-1",PlcRole.PalletSide1Applicator),("pallet-app-2",PlcRole.PalletSide2Applicator)};
        _plcs=roles.Select(p=>new PlcView(p.Item1,p.Item2,true,DateTimeOffset.UtcNow,null,PlcExecutionState.Running,10,1,1,Exchange:new(20,DateTimeOffset.UtcNow,true,false,
            [new("Запрос",p.Item2==PlcRole.RollLine),new("Готов",true),new("Этикетка готова",false),
                new("Запрос нанесения",p.Item2==PlcRole.PalletLine),new("Печать завершена",false),new("Авария",false)],
            true,p.Item2 is PlcRole.RollLine or PlcRole.PalletLine?_product.Code:null))).ToArray();
        _io=_plcs.Skip(2).Select(p=>new PlcServiceIoView(p.Id,true,[new("Дома",true),new("Этикетка",false),new("Подушка",false),new("Нижнее положение",false)],
            [new("Поддув",false),new("Вакуум",false),new("Вперёд",false),new("Назад",false)])).ToArray();
        _settings=new(1,[.._plcs.Select((p,i)=>new DeviceAddress(NetworkDeviceKind.Plc,p.Id,"192.0.2."+(10+i),102)),
            new(NetworkDeviceKind.WindowsPrinter,"Roll","PM43 — Рулон",0),
            new(NetworkDeviceKind.Printer,"PalletSide1","192.0.2.31",9100),new(NetworkDeviceKind.Printer,"PalletSide2","192.0.2.32",9100)]);
        _trace=_plcs.SelectMany((plc,i)=>new PlcTraceEntry[]{
            new(2*i+1,DateTimeOffset.UtcNow,plc.Id,plc.Role,PlcTraceDirection.Tx,"Чтение DB","DB100.DBB0 · 28 байт"),
            new(2*i+2,DateTimeOffset.UtcNow,plc.Id,plc.Role,PlcTraceDirection.Rx,"Чтение DB","DB100.DBB0 · 28 байт","504C5337",2*i+1)
        }).ToArray();
        foreach(var marker in Enum.GetValues<MarkerId>())Prepare(marker,JobStage.Applied);
        Log("Форма","Автономный тест интерфейса. Все данные и команды имитируются.");
    }
    public UiSnapshot Snapshot(){lock(_gate)return SnapshotCore();}
    private UiSnapshot SnapshotCore()=>new(_revision,true,false,true,_product,_roll,_pallet,_markers.ToArray(),_plcs.ToArray(),_journal.ToArray(),_history.Where(row=>row.Stage==JobStage.Applied).ToArray(),
        new(true,0,DateTimeOffset.UtcNow,null),_previews.Values.ToArray(),new(_product.Code,true,DateTimeOffset.UtcNow),
        new(_rollEnabled,PalletEnabled,!_markers[0].CanApply,!_markers.Skip(1).Any(m=>m.CanApply),PalletSide1Enabled:_palletSide1Enabled,PalletSide2Enabled:_palletSide2Enabled),[],new(_settings.LineNumber,false,false),_io.ToArray(),[],
        ApplicatorAlarms:_applicatorAlarms);
    public UiReply Handle(UiRequest request) {
        lock(_gate) {
            try {
                switch(request.Kind) {
                    case CommandKind.Snapshot:return Reply(request);
                    case CommandKind.ReadApplicatorJournal:
                        return new(request.Id,true,"",SnapshotCore(),ApplicatorJournal:_applicatorJournal);
                    case CommandKind.ReadPlcTrace:
                        long after=request.TraceSession==_traceSession?request.TraceAfter:0;
                        return new(request.Id,true,"",SnapshotCore(),PlcTrace:new(_traceSession,_trace.Length,
                            _trace.Where(entry=>entry.Sequence>after&&(request.PlcId is null||request.PlcId==entry.PlcId)).ToArray()));
                    case CommandKind.ListLocalArticles:
                        if(request.Offset<0||request.PageSize is <1 or >200)throw new ArgumentException("Некорректный диапазон.");
                        return new(request.Id,true,"Тестовые данные формы",SnapshotCore(),Articles:new(_articles.Count,request.Offset,ArticleColumns,_articles.Skip(request.Offset).Take(request.PageSize).ToArray()));
                    case CommandKind.ListLocalBatches:
                        if(request.Offset<0||request.PageSize is <1 or >200)throw new ArgumentException("Некорректный диапазон.");
                        var batches=DemoBatches().ToArray();
                        int focus=Array.FindIndex(batches,row=>row.Id==request.BatchId);
                        int offset=focus<0?request.Offset:focus/request.PageSize*request.PageSize;
                        return new(request.Id,true,"",SnapshotCore(),Batches:new(batches.Length,offset,batches.Skip(offset).Take(request.PageSize).ToArray()));
                    case CommandKind.ListBatchProducts:
                        var products=request.BatchId==1?_history.Where(row=>row.Stage==JobStage.Applied):Enumerable.Empty<PrintHistoryRow>();
                        return new(request.Id,true,"",SnapshotCore(),BatchProducts:products.Skip(request.Offset).Take(request.PageSize+1).ToArray(),
                            BatchRollCount:products.LongCount(row=>row.Marker==MarkerId.Roll));
                    case CommandKind.ReadCurrentErpBatch:
                        return new(request.Id,true,"",SnapshotCore(),CurrentErpBatch:_product);
                    case CommandKind.ReconcilePrintedRolls:
                        return new(request.Id,true,"",SnapshotCore(),PrintedRolls:new(2,1,0,0,0,0,1));
                    case CommandKind.SendPrintedRolls:
                        return new(request.Id,true,"",SnapshotCore(),PrintedRolls:new(2,1,0,1,0,0));
                    case CommandKind.AddLocalBatch:
                        if(!int.TryParse(request.BatchNumber,out var batchNumber)||batchNumber<1||request.BatchDate is not {} batchDate||
                            !_articles.Any(article=>Field(article,"ProductEKN")==request.ProductEkn))
                            throw new ArgumentException("Укажите артикул, номер и дату партии.");
                        var existing=DemoBatches().FirstOrDefault(row=>row.ProductEkn==request.ProductEkn&&
                            row.BatchNumber==batchNumber&&row.BatchDate==batchDate);
                        if(existing is not null)
                            return new(request.Id,true,"Партия уже существует.",SnapshotCore(),RegisteredBatch:new(existing.Id,false));
                        var added=new BatchTableRow(request.ProductEkn,request.ProductEkn!,batchNumber,batchDate,false,1000+_addedBatches.Count);
                        _addedBatches.Insert(0,added);
                        return new(request.Id,true,"Партия добавлена.",SnapshotCore(),RegisteredBatch:new(added.Id,true));
                    case CommandKind.ListArticleTemplates:
                        return new(request.Id,true,"",SnapshotCore(),ArticleTemplates:new(["Roll/roll.mxl"],["Pallet/pallet.mxl"]));
                    case CommandKind.ReadArticleForEdit:
                        var editable=_articles.Single(r=>Field(r,"ProductEKN")==request.ProductCode);
                        return new(request.Id,true,"",SnapshotCore(),ArticleEdit:new(Field(editable,"ProductEKN")!,LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(editable,WireJson.Options)),
                            ArticleFields.All.ToDictionary(f=>f.Name,f=>editable[Array.IndexOf(ArticleColumns,f.Name)],StringComparer.Ordinal)),
                            ArticleTemplates:new(["Roll/roll.mxl"],["Pallet/pallet.mxl"]));
                    case CommandKind.UpdateLocalArticle:
                        var edited=_articles.Single(r=>Field(r,"ProductEKN")==request.ProductCode);
                        if(request.ExpectedArticleVersion!=LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(edited,WireJson.Options)))throw new InvalidOperationException("Тестовая версия артикула устарела.");
                        var draft=request.ManualArticle??throw new ArgumentException("Нет полей.");
                        string nextEkn=PackLabelling.Core.ManualArticles.Validate(draft).Ekn!;
                        if(_articles.Any(r=>r!=edited&&Field(r,"ProductEKN")==nextEkn))throw new ArgumentException("Артикул с таким EKN уже существует.");
                        foreach(var field in ArticleFields.All)edited[Array.IndexOf(ArticleColumns,field.Name)]=draft.Fields.GetValueOrDefault(field.Name);
                        Log("Артикул","Изменён только тестовый каталог.");return Reply(request);
                    case CommandKind.CreateManualArticle:
                        var created=PackLabelling.Core.ManualArticles.Validate(request.ManualArticle??throw new ArgumentException("Нет полей."));
                        if(_articles.Any(r=>Field(r,"ProductEKN")==created.Ekn))throw new ArgumentException("Артикул с таким EKN уже существует.");
                        _articles.Add(ArticleColumns.Select(created.Value).ToArray());
                        return Reply(request);
                    case CommandKind.DeleteLocalArticle:
                        var removed=_articles.Single(r=>Field(r,"ProductEKN")==request.ProductCode);
                        if(request.ExpectedArticleVersion!=LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(removed,WireJson.Options)))throw new InvalidOperationException("Тестовая версия артикула устарела.");
                        _articles.Remove(removed);
                        return Reply(request);
                    case CommandKind.Preview:
                        if(request.JobId is not {} job||!_images.TryGetValue(job,out var image))throw new InvalidOperationException("Тестовый отпечаток не найден.");
                        return new(request.Id,true,"Тестовый макет",SnapshotCore(),Preview:image);
                    case CommandKind.GetEquipmentSettings:
                        return new(request.Id,true,"",SnapshotCore(),EquipmentSettings:SettingsView());
                    case CommandKind.ListWindowsPrinters:
                        return new(request.Id,true,"",SnapshotCore(),WindowsPrinters:new(["PM43 — Рулон","PM43 — Поддон 1","PM43 — Поддон 2"],"Тестовая служба"));
                    case CommandKind.ReadArticlePreview:
                        var previewRow=request.PreviewSource==PreviewArticleSource.ErpCurrent?_articles[1]:_articles.SingleOrDefault(r=>request.ProductEkn is {} ekn?Field(r,"ProductEKN")==ekn:Field(r,"ProductEKN")==request.ProductCode)??throw new ArgumentException("Тестовый артикул не найден.");
                        var previewProduct=ProductFor(previewRow);
                        var fields=ArticleColumns.Select((name,i)=>(name,value:previewRow[i])).Where(p=>p.value is not null&&p.name is not ("local_fields" or "cached_utc")).ToDictionary(p=>p.name,p=>p.value!,StringComparer.Ordinal);
                        fields["Номенклатура"]=previewProduct.Name;fields["НомерПартии"]=previewProduct.Batch;fields["ДатаВыпускаБезВека"]="20.10.26";
                        // Match the normalized job fields returned by SelectedArticlePreviewSource.
                        fields["PRODUCT_CODE"]=previewProduct.Code;fields["PRODUCT_NAME"]=previewProduct.Name;
                        fields["BatchNumber"]=previewProduct.Batch;fields["BatchDate"]="2026-10-20";
                        fields["BATCH"]=previewProduct.Batch;fields["BATCH_DATE"]="20.10.2026";fields["BATCH_DATE_SHORT"]="20.10.26";
                        fields["НормативныйДокумент"]="ТУ ТЕСТ";fields["РазмерРулона"]="1 × 10";fields["Масса1квм"]="4,0";fields["ПлощадьРулона"]="10";fields["Бригада"]="2";
                        return new(request.Id,true,"",SnapshotCore(),ArticlePreview:new(previewProduct,request.Marker??MarkerId.Roll,fields,null,[],request.PreviewSource??PreviewArticleSource.Local));
                    case CommandKind.SaveEquipmentSettings:
                        if(_rollEnabled||PalletEnabled||_markers.Any(m=>m.CanApply))throw new InvalidOperationException("Отключите маркировку рулона и поддона и завершите отпечатки.");
                        if(request.ExpectedSettingsRevision!=_settingsRevision)throw new InvalidOperationException("Нажмите ОБНОВИТЬ и повторите изменение.");
                        var settings=request.EquipmentSettings??throw new ArgumentException("Настройки не переданы.");
                        if(settings.LineNumber is <1 or >999999||settings.Devices.Length!=8||settings.Devices.Any(d=>!System.Net.IPAddress.TryParse(d.IpAddress,out _)||d.Port is <1 or >65535))throw new ArgumentException("Проверьте номер линии, IP и порты.");
                        _settings=settings;_settingsRevision++;Log("Настройки","Тестовые изменения сохранены только в памяти.");
                        return new(request.Id,true,"Только память тестовой формы",SnapshotCore(),EquipmentSettings:SettingsView());
                    case CommandKind.Start:
                    case CommandKind.Pause:throw new InvalidOperationException("Используйте чекбоксы маркировки.");
                    case CommandKind.SetMarking:
                        bool enabled=request.Enabled??true;
                        if(request.UnitKind==UnitKind.Roll)_rollEnabled=enabled;
                        else {
                            if(request.Marker!=MarkerId.PalletSide2)_palletSide1Enabled=enabled;
                            if(request.Marker!=MarkerId.PalletSide1)_palletSide2Enabled=enabled;
                        }
                        Log("Маркировка","Тестовый флажок изменён.");break;
                    case CommandKind.SelectManualBatch:
                        var batchArticle=_articles.SingleOrDefault(r=>Field(r,"ProductEKN")==request.ProductEkn)
                            ??throw new ArgumentException("Тестовый артикул не найден.");
                        if(request.BatchNumber is not {Length:>0} selectedNumber||request.BatchDate is not {} selectedDate)
                            throw new ArgumentException("Укажите номер и дату партии.");
                        _product=ProductFor(batchArticle) with {Batch=selectedNumber,BatchDate=selectedDate};
                        _roll=_roll with{Product=_product};_pallet=_pallet with{Product=_product};
                        Log("Партия","Выбрана тестовая партия "+selectedNumber);
                        break;
                    case CommandKind.SelectProduct:
                        if(_rollEnabled||PalletEnabled)throw new InvalidOperationException("Отключите маркировку рулона и поддона.");
                        var row=_articles.SingleOrDefault(r=>Field(r,"ProductEKN")==request.ProductCode)??throw new ArgumentException("Тестовый артикул не найден.");
                        _product=ProductFor(row);_roll=_roll with{Product=_product};_pallet=_pallet with{Product=_product};
                        foreach(var marker in Enum.GetValues<MarkerId>())Prepare(marker,JobStage.Applied);
                        Log("Продукт","Выбран тестовый артикул "+_product.Code);break;
                    case CommandKind.Print:
                    case CommandKind.Apply:
                    case CommandKind.Reset:
                        var id=request.Marker??throw new ArgumentException("Выберите маркиратор.");int index=(int)id;
                        if(request.Kind==CommandKind.Print){Prepare(id,JobStage.Printed);_markers[index]=_markers[index] with{CanApply=true,ManualLabelReady=true,Phase="ОТПЕЧАТОК ГОТОВ"};}
                        else if(request.Kind==CommandKind.Apply){if(!_markers[index].ManualLabelReady)throw new InvalidOperationException("Сначала выполните тестовую печать.");_markers[index]=_markers[index] with{CanApply=false,ManualLabelReady=false,Phase="НАНЕСЕНО"};SetLatestStage(id,JobStage.Applied);}
                        else {_markers[index]=_markers[index] with{CanApply=false,ManualLabelReady=false,Phase="ГОТОВ",Error=null};_applicatorAlarms[index]=new(id,true);}
                        Log(id.ToString(),"Тестовая команда: "+request.Kind+". Физических действий нет.");break;
                    case CommandKind.SetServiceOutput:
                        if(_rollEnabled||PalletEnabled)throw new InvalidOperationException("Для сервисных выходов отключите маркировку рулона и поддона.");
                        int plc=Array.FindIndex(_io,x=>x.PlcId==request.PlcId);if(plc<0)throw new ArgumentException("Выберите тестовый аппликатор.");
                        _io[plc]=_io[plc] with{Outputs=_io[plc].Outputs.Select(o=>o.Name==request.OutputName?o with{Active=request.OutputState??false}:o).ToArray()};
                        Log("Сервис","Изменён только экранный индикатор выхода.");break;
                    default:throw new InvalidOperationException("Эта операция не входит в автономную проверку формы.");
                }
                return Reply(request);
            } catch(Exception ex){return new(request.Id,false,ex.Message,SnapshotCore());}
        }
    }
    private IEnumerable<BatchTableRow> DemoBatches()=>_addedBatches.Concat(_articles.Select((article,index)=>{
        var product=ProductFor(article);
        return new BatchTableRow(Field(article,"ProductEKN"),product.Code,int.Parse(product.Batch),product.BatchDate,index==0,index+1);
    }));

    private UiReply Reply(UiRequest request)=>new(request.Id,true,"Тест формы: команда имитирована",SnapshotCore());
    private EquipmentSettingsView SettingsView()=>new(_settingsRevision,_settings,_settings.LineNumber,false,!_rollEnabled&&!PalletEnabled&&!_markers.Any(m=>m.CanApply),
        "ТЕСТ ФОРМЫ: адреса и номер хранятся только в памяти до закрытия. SQL и оборудование не используются.",DateTimeOffset.UtcNow);
    private void Log(string zone,string message){_revision++;_journal.Insert(0,new(_revision,DateTimeOffset.Now,zone,message,"Тест формы"));if(_journal.Count>100)_journal.RemoveAt(_journal.Count-1);}
    private void SetLatestStage(MarkerId marker,JobStage stage){int index=_history.FindIndex(h=>h.Marker==marker);if(index>=0)_history[index]=_history[index] with{Stage=stage};}
    private void Prepare(MarkerId marker,JobStage stage) {
        var unit=marker==MarkerId.Roll?_roll:_pallet;byte[] png=DrawLabel(marker,unit);
        Guid job=Guid.NewGuid();uint sequence=(uint)(_history.Count+1);
        var info=new LabelPreviewInfo(job,marker,unit.Number,_product.Code,LabelIdentity.UnitHash(unit),sequence,DateTimeOffset.UtcNow,
            marker==MarkerId.Roll?800:900,600,203,0,"Тест формы",["Демонстрационный растр интерфейса. PRN не создаётся."],LabelIdentity.Hash(Encoding.UTF8.GetBytes("FORM-TEST-ONLY")),LabelIdentity.Hash(png));
        _images[job]=new(info,png);_previews[marker]=info;_history.Insert(0,new(job,DateTimeOffset.Now,marker,unit.Number,stage,true));
        if(_history.Count>100){var old=_history[^1];_history.RemoveAt(_history.Count-1);if(!_previews.Values.Any(p=>p.JobId==old.Id))_images.Remove(old.Id);}
    }
    private static byte[] DrawLabel(MarkerId marker,UnitData unit) {
        using var bitmap=new Bitmap(marker==MarkerId.Roll?800:900,600);using var g=Graphics.FromImage(bitmap);g.Clear(Color.White);
        using var title=new Font("Segoe UI",25,FontStyle.Bold);using var font=new Font("Segoe UI",19);using var pen=new Pen(Color.Black,3);
        g.DrawRectangle(pen,14,14,bitmap.Width-28,572);g.DrawString("ПРЕДПРИЯТИЕ-ИЗГОТОВИТЕЛЬ",title,Brushes.Black,30,28);
        g.DrawString("ТЕСТ ФОРМЫ · НЕ ДЛЯ ПРОИЗВОДСТВА",font,Brushes.Black,30,92);
        g.DrawString(marker==MarkerId.Roll?"РУЛОН · 100 × 75 мм":"ПОДДОН · 150 × 100 мм",title,Brushes.Black,30,160);
        g.DrawString("Артикул: "+unit.Product.Code+"\nИзделие: "+unit.Number+"\nПартия: "+unit.Product.Batch+"\n"+unit.Product.Name,font,Brushes.Black,new RectangleF(30,225,bitmap.Width-60,210));
        g.DrawRectangle(pen,30,465,bitmap.Width-60,76);g.DrawString("Демонстрационный макет",font,Brushes.Black,48,482);
        using var stream=new MemoryStream();bitmap.Save(stream,ImageFormat.Png);return stream.ToArray();
    }
    private static string? Field(string?[] row,string name)=>row[Array.IndexOf(ArticleColumns,name)];
    private static ProductData ProductFor(string?[] row) {
        string code=Field(row,"ProductEKN")!;
        return new(code,Field(row,"ProductCategory")+" · "+Field(row,"ProductMark"),
            (525+(int.TryParse(code,out int number)?number:0)).ToString(),new(2026,10,20));
    }
    private static string?[] ArticleRow(int number) {
        var values=ArticleColumns.ToDictionary(c=>c,c=>(string?)null,StringComparer.Ordinal);
        values["ProductCode"]=number.ToString("D8");values["LabelTemplate"]="FORM-TEST";values["PalletLabelTemplate"]="FORM-TEST-PALLET";
        values["QREnabled"]=number%2==0?"1":"0";values["QRErrorCorrection"]=number%2==0?"H":"M";values["ProductEKN"]=number.ToString("D6");values["ProductCategory"]="Тестовый материал";values["ProductMark"]="TEST-"+number.ToString("D3");
        values["ProductType"]="Для проверки интерфейса";values["Standart"]="Тестовый документ";values["RollDimensions"]="1000 × 850";values["ProductMaterial"]="Демонстрационные данные";
        values["Mass1sqm"]="3,5";values["SinglePackQuantity"]="1";values["GroupPackQuantity"]="24";values["ProductCategoryEN"]="Demo material";values["ProductMarkEN"]="TEST-"+number;
        values["cached_utc"]="2026-10-20 06:00:00.0000000";values["local_fields"]=JsonSerializer.Serialize(new{Комментарий=number==235?new string('Ж',12000)+" КОНЕЦ ПОЛЯ":"Тестовая строка "+number});
        return ArticleColumns.Select(c=>values[c]).ToArray();
    }
    internal static void Check() {
        var demo=new FormDemoData();var page=demo.Handle(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:200,PageSize:100));
        if(page.Articles is not {Total:235,Rows.Length:35}||page.Articles.Columns.Length!=ArticleColumns.Length||ArticleFields.All.Any(f=>!ArticleColumns.Contains(f.Name,StringComparer.Ordinal))||Field(page.Articles.Rows[^1],"ProductCode")!="00000235")throw new InvalidOperationException("Form-only article data is incomplete.");
        var snapshot=demo.Snapshot();foreach(var preview in snapshot.Previews??[]) {
            var image=demo.Handle(new(Guid.NewGuid(),CommandKind.Preview,JobId:preview.JobId)).Preview;
            if(image?.Png is null||LabelIdentity.Hash(image.Png)!=preview.PngSha256)throw new InvalidOperationException("Form-only PNG validation failed.");
        }
        demo.Handle(new(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll));
        if(!demo.Snapshot().Markers[0].CanApply)throw new InvalidOperationException("Form-only print did not update the marker.");
        demo.Handle(new(Guid.NewGuid(),CommandKind.Apply,MarkerId.Roll));
        if(demo.Snapshot().Markers[0].CanApply)throw new InvalidOperationException("Form-only application did not complete.");
    }
}
