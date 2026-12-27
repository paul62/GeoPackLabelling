using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class DatabaseIntegrationChecks {
    private static void Check(bool value,string message) { if(!value)throw new Exception(message); }
    private static async Task Fails<T>(Func<Task> operation) where T:Exception {
        bool failed=false;try{await operation();}catch(T){failed=true;}
        Check(failed,"Expected "+typeof(T).Name+".");
    }
    public static async Task<int> RunAsync(string root) {
        string pg=Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")??throw new InvalidOperationException("Missing test local SQL connection.");
        string ms=Environment.GetEnvironmentVariable("PACKLABELLING_TEST_MSSQL_CONNECTION")??throw new InvalidOperationException("Missing test MS SQL connection.");
        if(new SqlConnectionStringBuilder(pg).InitialCatalog!="packlabelling_local_tests"||new SqlConnectionStringBuilder(ms).InitialCatalog!="packlabelling_tests")
            throw new InvalidOperationException("Database integration checks require isolated databases named packlabelling_local_tests and packlabelling_tests.");
        await InitializeAsync(root,pg,ms);
        pg=new SqlConnectionStringBuilder(pg){UserID="packlabelling_ci_app",Password="CI_application_only_2026!",IntegratedSecurity=false}.ConnectionString;
        await using var local=new LocalSqlRepository(pg,"ci-station",48);
        var remote=new MsSqlRemoteStore(ms);
        UnitData? roll=null;
        int failed=0;
        var cases=new (string,Func<Task>)[] {
            ("Confirmed full article snapshot, active selection and shift uniqueness survive real SQL restart",async()=> {
                var options=new EquipmentOptions{StationId="ci-station"};options.BatchPolicy.TimeZoneId="UTC";
                var clock=new BatchPolicyChecks.Clock();var state=new RuntimeState(options,clock);var batches=new BatchCoordinator(options,state);
                await local.StoreArticleAsync(ArticleChecks.Example("BAT001"),default);
                var first=(await local.ReadArticleAsync("BAT001",default))!;
                var change=new BatchChangeRequest("sql-batch",UnitKind.Roll,1,first.Code,"",batches.Current.Key);
                var stamp=batches.CreateConfirmation(change,first,first.Product(),false);
                // Caching the article also registers its ERP batch. Use a distinct,
                // unregistered batch to exercise the existing-batch-only guard.
                var missingProduct=first.Product() with{Batch="43"};
                var missing=batches.CreateConfirmation(change,first,missingProduct,false);
                await Fails<InvalidOperationException>(()=>local.SaveBatchConfirmationAsync(first,missing,default,existingBatchOnly:true));
                var selected=await local.SaveBatchConfirmationAsync(first,stamp,default,existingBatchOnly:true);batches.ObserveSelection(selected);
                Check(batches.AdmissionReason(selected.Product()) is null,"Real SQL confirmation was not authoritative.");
                await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
                var restored=(await restarted.ReadActiveArticleAsync(default))!;
                Check(restored.Code==first.Code&&restored.Fields.SequenceEqual(first.Fields)&&batches.Read(restored)?.SourceHash==BatchCoordinator.Fingerprint(restored),"The active row or its hash did not survive SQL restart.");
                var replacement=restored with{Fields=restored.Fields.SetItem("Mass1sqm","5,0"),CachedUtc=DateTimeOffset.UtcNow.AddMilliseconds(1)};
                stamp=batches.CreateConfirmation(change,replacement,replacement.Product(),false);
                await local.SaveBatchConfirmationAsync(replacement,stamp,default,replaceSource:true);
                first=(await local.ReadArticleAsync(first.Code,default))!;
                Check(first.Value("Mass1sqm")=="5,0"&&batches.Read(first)?.SourceHash==BatchCoordinator.Fingerprint(first),"Atomic full-row ERP replacement lost fields or its confirmation.");
                await local.StoreArticleAsync(ArticleChecks.Example("BAT002"),default);
                var second=(await local.ReadArticleAsync("BAT002",default))!;
                var next=batches.CreateConfirmation(change with{LineProductCode=second.Code},second,second.Product(),false);
                await local.SaveBatchConfirmationAsync(second,next,default);
                Check((await local.ReadActiveArticleAsync(default))?.Code==second.Code&&(await local.ReadArticleAsync(first.Code,default))!.LocalFields.GetValueOrDefault(BatchCoordinator.ActiveKey) is null,"Selecting another product left two active snapshots.");
                await Fails<InvalidOperationException>(()=>local.SaveBatchConfirmationAsync(second with{CachedUtc=second.CachedUtc.AddTicks(1)},next,default));
                Check((await local.ReadActiveArticleAsync(default))?.Code==second.Code,"A failed compare-and-save cleared the active snapshot.");
                clock.Utc=new(2026,11,10,8,0,0,TimeSpan.Zero);
                var reused=stamp with{ShiftKey=batches.Current.Key,ShiftStartLocal=batches.Current.StartLocal,ConfirmedUtc=clock.Utc};
                await Fails<InvalidOperationException>(()=>local.SaveBatchConfirmationAsync(first,reused,default));
                var rejectedReplacement=first with{Fields=first.Fields.SetItem("Mass1sqm","99"),CachedUtc=DateTimeOffset.UtcNow.AddMilliseconds(2)};
                reused=reused with{SourceHash=BatchCoordinator.Fingerprint(rejectedReplacement)};
                await Fails<InvalidOperationException>(()=>local.SaveBatchConfirmationAsync(rejectedReplacement,reused,default,replaceSource:true));
                Check((await local.ReadArticleAsync(first.Code,default))!.Value("Mass1sqm")=="5,0","Failed shift confirmation partially replaced the frozen ERP row.");
                Check((await local.ReadActiveArticleAsync(default))?.Code==second.Code,"A reused batch changed the active production row.");
            }),
            ("Batches retain history while each ERP confirmation refreshes the same EKN",async()=> {
                const string ekn="000073";
                var first=ArticleChecks.Example(ekn);
                await local.StoreArticleAsync(first,default);
                var options=new EquipmentOptions{StationId="ci-station"};options.BatchPolicy.TimeZoneId="UTC";
                var clock=new BatchPolicyChecks.Clock();var batches=new BatchCoordinator(options,new RuntimeState(options,clock));
                var change=new BatchChangeRequest("line-ekn",UnitKind.Roll,1,first.Code,"",batches.Current.Key);
                await local.SaveBatchConfirmationAsync(first,batches.CreateConfirmation(change,first,first.Product(),false),default,replaceSource:true);
                var source=BatchCoordinator.WithBatch(first,"43",new(2026,10,17));
                source=source with{Fields=source.Fields.SetItem("ProductCode","NEW00073").SetItem("ProductCategory","Обновлённый артикул"),CachedUtc=DateTimeOffset.UtcNow};
                change=change with{RequestSequence=2,LineProductCode=source.Code};
                var stamp=batches.CreateConfirmation(change,source,source.Product(),false);
                await local.SaveBatchConfirmationAsync(source,stamp,default,replaceSource:true);

                var updated=await local.ReadArticleByEknAsync(ekn,default);
                Check(updated?.Code==source.Code&&updated.Product().Batch=="43"&&updated.Value("ProductCategory")=="Обновлённый артикул","The EKN lookup did not return the refreshed article and current batch.");
                var page=await local.ListBatchesAsync(0,200,default);
                var rows=page.Rows.Where(r=>r.ProductEkn==ekn).ToArray();
                Check(rows.Length==2&&rows[0] is {BatchNumber:43,Active:true}&&rows[1] is {BatchNumber:42,Active:false},"Refreshing the EKN lost historical batches or split the legacy identity.");
                var articles=await local.ListArticlesAsync(0,200,default);
                int eknColumn=Array.IndexOf(articles.Columns,"ProductEKN");
                Check(articles.Rows.Count(row=>row[eknColumn]==ekn)==1,"Changing the old ERP code created a second article for the same EKN.");
                Check(!articles.Columns.Contains("BatchNumber")&&!articles.Columns.Contains("BatchDate"),"Batch columns remained in the article table.");
                options.Markers.Add(new(){Id=MarkerId.Roll});
                var preview=new SelectedArticlePreviewSource(local,new ErpArticleSource(ms),new RuntimeState(options),options,root);
                var data=await preview.ReadAsync(MarkerId.Roll,null,PreviewArticleSource.Local,default,ekn:ekn);
                Check(data.Product.Code==source.Code&&data.Fields["ProductEKN"]==ekn&&data.Fields["BATCH"]=="43","Preview ignored EKN or lost the separate batch values.");
                var oldBatch=BatchCoordinator.WithBatch(source,"42",new(2026,10,16));
                clock.Utc=clock.Utc.AddDays(1);
                var reused=batches.CreateConfirmation(change with{ShiftKey=batches.Current.Key},oldBatch,oldBatch.Product(),false);
                await Fails<InvalidOperationException>(()=>local.SaveBatchConfirmationAsync(oldBatch,reused,default,replaceSource:true));
                Check((await local.ReadActiveArticleAsync(default))?.Product().Batch=="43","A rejected EKN batch changed the active selection.");
            }),
            ("Upgrading SQL keeps legacy batches and asks for confirmation by EKN",async()=> {
                await using var admin=new SqlConnection(Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!);
                await admin.OpenAsync();
                await using var tx=(SqlTransaction)await admin.BeginTransactionAsync();
                using(var oldSchema=new SqlCommand(@"DROP TABLE marking.batches;
DROP INDEX ux_labeldata_ekn ON dbo.LabelData;
DROP INDEX ux_labeldata_legacy ON dbo.LabelData;
ALTER TABLE dbo.LabelData DROP CONSTRAINT ck_labeldata_identity;
ALTER TABLE dbo.LabelData ALTER COLUMN ProductCode nvarchar(8) COLLATE Latin1_General_100_BIN2 NOT NULL;
EXEC(N'ALTER TABLE dbo.LabelData ADD CONSTRAINT pk_test_old_article PRIMARY KEY(ProductCode)');
ALTER TABLE dbo.LabelData ADD BatchNumber int NULL, BatchDate date NULL;",admin,tx))
                    await oldSchema.ExecuteNonQueryAsync();
                const string priorStamp="{\"version\":1,\"shiftKey\":\"previous-shift\"}";
                using(var oldRow=new SqlCommand(@"INSERT dbo.LabelData(ProductCode,ProductEKN,ProductCategory,BatchNumber,BatchDate,cached_utc,local_fields)
VALUES(N'LEGACY01',N'091234',N'Старая запись',515,'20261018',SYSUTCDATETIME(),@json),
 (N'LEGACY02',NULL,N'Без ЕКН',534,'20261017',SYSUTCDATETIME(),N'{}');",admin,tx)) {
                    oldRow.Parameters.AddWithValue("@json",JsonSerializer.Serialize(new Dictionary<string,string> {
                        [BatchCoordinator.ActiveKey]="1",[BatchCoordinator.MetadataKey]=priorStamp,["Custom"]="keep"
                    }));
                    await oldRow.ExecuteNonQueryAsync();
                }
                string schema=await File.ReadAllTextAsync(Path.Combine(root,"sql/009-mssql-local.sql"));
                for(int attempt=0;attempt<2;attempt++) {
                    using var upgrade=new SqlCommand(schema,admin,tx);await upgrade.ExecuteNonQueryAsync();
                }
                using var verify=new SqlCommand(@"SELECT COUNT(*) FROM marking.batches b
JOIN dbo.LabelData a ON b.product_code=a.ProductCode
WHERE COL_LENGTH(N'dbo.LabelData',N'BatchNumber') IS NULL AND COL_LENGTH(N'dbo.LabelData',N'BatchDate') IS NULL
 AND JSON_VALUE(a.local_fields,'$.__packlabelling_batch') IS NULL
 AND ((b.product_code=N'LEGACY01' AND b.product_ekn=N'091234' AND b.batch_number=515 AND b.batch_date='20261018'
       AND b.is_active=0 AND JSON_VALUE(b.confirmation,'$.shiftKey')=N'previous-shift'
       AND JSON_VALUE(a.local_fields,'$.Custom')=N'keep')
  OR (b.product_code=N'LEGACY02' AND b.product_ekn IS NULL AND b.batch_number=534));",admin,tx);
                Check(Convert.ToInt32(await verify.ExecuteScalarAsync())==2,"Legacy batch migration lost data or retained a legacy active marker.");
                await tx.RollbackAsync();
            }),
            ("Manual article insert is durable, unique and protected from ERP overwrite",async()=> {
                var draft=ManualArticleChecks.Draft();
                await local.CreateManualArticleAsync(draft,default);
                await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
                var article=await restarted.ReadArticleAsync("N00001",default);
                Check(article is {IsManual:true}&&article.Product(requireBatch:false).Name=="Ручной артикул"&&article.Batch() is null,"Manual article did not survive a new repository instance.");
                await Fails<InvalidOperationException>(()=>local.CreateManualArticleAsync(draft,default));
                await local.StoreArticleAsync(article! with{Fields=article!.Fields.SetItem("ProductCategory","ERP replacement"),LocalFields=article.LocalFields.Clear(),CachedUtc=DateTimeOffset.UtcNow.AddMinutes(1)},default);
                Check((await local.ReadArticleAsync("N00001",default))!.Product(requireBatch:false).Name=="Ручной артикул","ERP overwrote a manual article.");
                int successes=0,duplicates=0;
                await Task.WhenAll(Enumerable.Range(0,8).Select(async _=>{try{await local.CreateManualArticleAsync(ManualArticleChecks.Draft("N00002"),default);Interlocked.Increment(ref successes);}catch(InvalidOperationException){Interlocked.Increment(ref duplicates);}}));
                Check(successes==1&&duplicates==7,"Concurrent manual inserts were duplicated or lost.");
            }),
            ("Local article edits are durable, versioned and preserve frozen production data",async()=> {
                var source=ArticleChecks.Example("ED0001") with{LocalFields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal).Add("Custom","keep").Add(BatchCoordinator.ActiveKey,"1").Add(BatchCoordinator.MetadataKey,"old-confirmation")};
                await local.StoreArticleAsync(source,default);
                await using(var c=new SqlConnection(pg)){await c.OpenAsync();using var q=new SqlCommand("UPDATE dbo.LabelData SET local_fields=@local WHERE ProductEKN=N'ED0001'",c);q.Parameters.AddWithValue("local",JsonSerializer.Serialize(source.LocalFields,WireJson.Options));await q.ExecuteNonQueryAsync();}
                var frozen=await local.ReadArticleAsync(source.Code,default);var edit=await local.ReadArticleForEditAsync(source.Code,default);
                var changed=new ManualArticleDraft(new(edit.Fields,StringComparer.Ordinal){["ProductCategory"]="Правка администратора",["EANCodeSingle"]=null});
                await local.UpdateLocalArticleAsync(source.Code,edit.Version,changed,default);
                await using var restarted=new LocalSqlRepository(pg,"ci-station",48);var saved=(await restarted.ReadArticleAsync(source.Code,default))!;
                Check(saved.Value("ProductCategory")=="Правка администратора"&&saved.Value("EANCodeSingle") is null&&saved.LocalFields.GetValueOrDefault("Custom")=="keep"&&!saved.IsManual,"Edit lost NULL/local fields, was not durable or converted an ERP article to manual.");
                Check(!saved.LocalFields.ContainsKey(BatchCoordinator.ActiveKey)&&!saved.LocalFields.ContainsKey(BatchCoordinator.MetadataKey)&&frozen!.Value("ProductCategory")==source.Value("ProductCategory"),"Editing reused an old batch confirmation or mutated the frozen record.");
                await Fails<InvalidOperationException>(()=>local.UpdateLocalArticleAsync(source.Code,edit.Version,changed,default));
                var current=await restarted.ReadArticleForEditAsync(source.Code,default);
                await Fails<InvalidOperationException>(()=>local.UpdateLocalArticleAsync(source.Code,current.Version,new(new(current.Fields){["ProductEKN"]="N00001"}),default));
                await Fails<ArgumentException>(()=>local.UpdateLocalArticleAsync(source.Code,current.Version,new(new(current.Fields){["EANCodeSingle"]="4601234567890"}),default));
                int success=0,conflict=0;
                await Task.WhenAll(Enumerable.Range(0,4).Select(async i=>{try{await local.UpdateLocalArticleAsync(source.Code,current.Version,new(new(current.Fields){["ProductCategory"]="Concurrent "+i}),default);Interlocked.Increment(ref success);}catch(InvalidOperationException){Interlocked.Increment(ref conflict);}}));
                Check(success==1&&conflict==3,"Concurrent editors overwrote each other instead of reporting a version conflict.");
                var manual=await local.ReadArticleForEditAsync("N00001",default);await local.UpdateLocalArticleAsync(manual.ProductCode,manual.Version,new(new(manual.Fields){["ProductCategory"]="Правка ручного артикула"}),default);
                Check((await local.ReadArticleAsync(manual.ProductCode,default))!.IsManual,"Editing lost manual origin and its ERP overwrite protection.");
                var latest=await local.ReadArticleForEditAsync(source.Code,default);
                const string renamed="ABC00091",copy="00000092";
                await local.CreateManualArticleAsync(new(new(latest.Fields){["ProductEKN"]=copy}),default);
                Check((await local.ReadArticleAsync(copy,default))!.Batch() is null,"Copy inherited production batches.");
                await local.UpdateLocalArticleAsync(source.Code,latest.Version,new(new(latest.Fields){["ProductEKN"]=renamed}),default);
                var moved=await local.ReadArticleAsync(renamed,default);
                Check(await local.ReadArticleAsync(source.Code,default) is null&&moved?.Batch()==source.Batch(),"Changing EKN did not carry the batch link.");
                var toDelete=await local.ReadArticleForEditAsync(renamed,default);
                await Fails<InvalidOperationException>(()=>local.DeleteLocalArticleAsync(renamed,latest.Version,default));
                await local.DeleteLocalArticleAsync(renamed,toDelete.Version,default);
                var retained=(await local.ListBatchesAsync(0,200,default)).Rows.Single(row=>row.ProductEkn==renamed);
                Check(await local.ReadArticleAsync(renamed,default) is null&&retained is {BatchNumber:42,Active:false},"Deleting the catalog row deleted or activated production history.");

            }),
            ("Registering a batch imports its article once and preserves the active party",async()=> {
                var article=ArticleChecks.Example("BA0001");
                var activeBefore=(await local.ReadActiveArticleAsync(default))?.Product();
                var date=new DateOnly(2026,11,23);
                await local.AddBatchAsync(article.Code,837,date,BatchCoordinator.WithBatch(article,"837",date),default);
                await local.AddBatchAsync(article.Code,837,date,BatchCoordinator.WithBatch(article,"837",date),default);
                var rows=(await local.ListBatchesAsync(0,200,default)).Rows;
                Check(rows.Single(r=>r.ProductEkn==article.Code) is {BatchNumber:837,Active:false} saved&&saved.BatchDate==date,
                    "Registering the batch duplicated or activated the record.");
                Check((await local.ReadActiveArticleAsync(default))?.Product()==activeBefore,
                    "Registering a batch changed the active party.");
            }),
            ("Real SQL remains connected with an empty catalog and never supplies a sample product",async()=> {
                var options=new EquipmentOptions{Simulation=false,StationId="ci-station",InitialProductCode="not-in-cache"};
                var state=new RuntimeState(options);
                using var worker=new DatabaseWorker(local,state,options,local);
                await worker.StartAsync(default);
                try {
                    await Eventually(()=>Task.FromResult(state.Snapshot().DatabaseConnected));
                    Check(state.Snapshot().Product.Code==""&&!state.Snapshot().Simulation&&!state.Running,"Empty real SQL was replaced with sample production data.");
                    state.SetMarking(UnitKind.Roll,false);state.SetMarking(UnitKind.Pallet,false);
                    var settings=new EquipmentSettingsManager(local,options,state);
                    Check((await settings.ReadAsync(default)).CanSave,"An empty catalog blocked real SQL equipment setup.");
                } finally {await worker.StopAsync(default);}
            }),
            ("Reference data is cached for offline use",async()=> {
                await local.CacheAsync(await remote.ReadReferencesAsync(["100241"],100,new([],[]),default),default);
                roll=await local.GetUnitAsync(UnitKind.Roll,"034827",default);
                Check(roll.Product.Code=="100241"&&roll.LengthMetres==850,"Cached unit differs from MS SQL.");
                Check((await local.GetProductAsync("100241",default)).Code=="100241","Product cache missing.");
            }),
            ("Only empty local batches can be deleted",async()=> {
                var article=ArticleChecks.Example("DEL001");
                var date=new DateOnly(2026,10,16);
                await local.StoreArticleAsync(article,default);
                var created=await local.AddBatchAsync(article.Code,43,date,BatchCoordinator.WithBatch(article,"43",date),default);
                var repeated=await local.AddBatchAsync(article.Code,43,date,BatchCoordinator.WithBatch(article,"43",date),default);
                Check(created.Created&&!repeated.Created&&repeated.Id==created.Id,"An identical batch did not return its existing identity.");
                await local.AddBatchAsync(article.Code,44,date,BatchCoordinator.WithBatch(article,"44",date),default);
                var batches=(await local.ListBatchesAsync(0,200,default)).Rows.Where(row=>row.ProductEkn==article.Code).ToArray();
                var empty=batches.Single(row=>row.BatchNumber==43);
                var used=batches.Single(row=>row.BatchNumber==44);
                var unit=new UnitData(UnitKind.Roll,"000001",BatchCoordinator.WithBatch(article,"44",date).Product(),0,0);
                var job=await local.GetOrCreateJobAsync("batch-deletion/applied",MarkerId.Roll,unit,default);
                await local.SetJobStageAsync(job.Id,JobStage.Applied,null,default);
                Check(!await local.DeleteEmptyBatchAsync(empty.Id,default),"An inactive empty batch was reported as active.");
                await Fails<InvalidOperationException>(()=>local.DeleteEmptyBatchAsync(used.Id,default));
                var remaining=(await local.ListBatchesAsync(0,200,default)).Rows.Where(row=>row.ProductEkn==article.Code).ToArray();
                Check(remaining.All(row=>row.Id!=empty.Id)&&remaining.Any(row=>row.Id==used.Id),"The used batch disappeared or the empty batch was retained.");
            }),
            ("Missing and expired data block printing",async()=> {
                await Fails<ReferenceDataUnavailableException>(async()=>{await local.GetUnitAsync(UnitKind.Roll,"missing",default);});
                var expired=new ProductData("expired","Test","batch",new(2026,1,1));
                await local.CacheAsync(new([expired],[],DateTimeOffset.UtcNow.AddHours(-49)),default);
                await Fails<ReferenceDataUnavailableException>(async()=>{await local.GetProductAsync("expired",default);});
                Check(local.GetReferenceDemand().ProductCodes.Contains("expired"),"Missing data was not queued for refresh.");
            }),
            ("Local jobs and requests deduplicate concurrently",async()=> {
                await Task.WhenAll(Enumerable.Range(0,20).Select(_=>local.AcceptRequestAsync("parallel",default,"034827")));
                var starts=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>local.TryStartRequestAsync("parallel",default)));
                Check(starts.Count(v=>v)==1,"Local request started twice.");
                var existing=await local.AcceptRequestAsync("parallel",default,"034828");
                Check(existing.UnitIdentity=="034827"&&existing.Stage==RequestStage.Running,"The original roll binding was overwritten.");
                var jobs=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>local.GetOrCreateJobAsync("parallel",MarkerId.Roll,roll!,default)));
                Check(jobs.Select(j=>j.Id).Distinct().Count()==1,"Local print job duplicated.");
                var frozen=await local.GetOrCreateJobAsync("parallel",MarkerId.Roll,roll! with{LengthMetres=1},default);
                Check(frozen.Unit.LengthMetres==850,"A frozen job changed with cached data.");
            }),
            ("SQL allocates one cycle for an offer and verifies it after reconnect",async()=> {
                const string key="RollLine/test/17/4";
                var assigned=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>local.AllocateWinderCycleAsync(key,"001132/100241",default)));
                Check(assigned.Distinct().Count()==1,"Repeated offers allocated different numbers.");
                Check(await local.AllocateWinderCycleAsync(key,"001132/100241",default,assigned[0])==assigned[0],"The allocation could not be verified.");
                await Fails<InvalidOperationException>(()=>local.AllocateWinderCycleAsync(key,"001133/100241",default));
                await Fails<InvalidOperationException>(()=>local.AllocateWinderCycleAsync(key,"001132/100241",default,assigned[0]+1));
            }),
            ("Restart retains history and marks interrupted jobs",async()=> {
                var ids=new List<Guid>();
                await using(var first=new LocalSqlRepository(pg,"ci-station",48)) {
                    foreach(var stage in new[]{JobStage.Sending,JobStage.Sent,JobStage.Printed,JobStage.Applied}) {
                        var job=await first.GetOrCreateJobAsync("restart/"+stage,MarkerId.Roll,roll!,default);
                        ids.Add(job.Id);await first.SetJobStageAsync(job.Id,stage,null,default);
                    }
                }
                await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
                await restarted.RecoverAsync(default);
                var rows=(await restarted.ReadHistoryAsync(default)).Where(r=>ids.Contains(r.Id)).ToArray();
                Check(rows.Length==1&&rows[0].Stage==JobStage.Applied,"The production list included unconfirmed work.");
                await using var connection=new SqlConnection(pg);
                await connection.OpenAsync();
                using var query=new SqlCommand("SELECT COUNT(*) FROM marking.print_jobs WHERE request_key LIKE N'restart/%' AND stage=@stage",connection);
                query.Parameters.AddWithValue("@stage",(int)JobStage.Uncertain);
                Check((int?)await query.ExecuteScalarAsync()==3,"Restart recovery lost the internal uncertain jobs.");
            }),
            ("Remote failure permits local work and later sync",async()=> {
                var settings=new EquipmentOptions{Simulation=false,StationId="ci-station",SyncPollMs=500,CacheRefreshMs=1000,CacheUnitLimitPerProduct=100};
                var state=new RuntimeState(settings);state.SetDatabase(true);
                var link=new SwitchableRemote(remote);
                using var worker=new DatabaseReplicationWorker(local,link,settings,state);
                await worker.StartAsync(default);
                try {
                    var job=await local.GetOrCreateJobAsync("offline",MarkerId.Roll,roll!,default);
                    await local.SetJobStageAsync(job.Id,JobStage.Printed,null,default);
                    await Eventually(async()=>await local.PendingCountAsync(default)>0&&state.Snapshot().Databases?.PendingRecords>0);
                    Check(state.Snapshot().DatabaseConnected,"Remote loss disabled the local repository.");
                    link.Online=true;
                    await Eventually(async()=>await local.PendingCountAsync(default)==0&&state.Snapshot().Databases?.RemoteConnected==true);
                    var row=await ReadRemoteAsync(ms,job.Id);
                    Check(row.Stage==(int)JobStage.Printed,"Offline result did not reach MS SQL.");
                } finally { await worker.StopAsync(default); }
            }),
            ("Lost acknowledgement does not duplicate a remote row",async()=> {
                var job=await local.GetOrCreateJobAsync("lost-ack",MarkerId.Roll,roll!,default);
                var row=await PendingAsync(local,job.Id);
                await remote.WriteJobsAsync([row],default); // Simulate a crash before local acknowledgement.
                Check((await local.ReadPendingAsync(100,default)).Any(r=>r.Job.Id==job.Id),"An unacknowledged record disappeared.");
                await remote.WriteJobsAsync([row],default);
                await local.AcknowledgeAsync([row],default);
                var stored=await ReadRemoteAsync(ms,job.Id);
                Check(stored.Count==1&&stored.Version==row.Version,"Repeated delivery duplicated the result.");
            }),
            ("A new local version stays pending during delivery",async()=> {
                var job=await local.GetOrCreateJobAsync("version-race",MarkerId.Roll,roll!,default);
                var older=await PendingAsync(local,job.Id);
                await local.SetJobStageAsync(job.Id,JobStage.Sent,null,default);
                await remote.WriteJobsAsync([older],default);await local.AcknowledgeAsync([older],default);
                var newer=await PendingAsync(local,job.Id);
                Check(newer.Version>older.Version&&newer.Job.Stage==JobStage.Sent,"Acknowledgement swallowed a newer local state.");
                await remote.WriteJobsAsync([newer],default);await local.AcknowledgeAsync([newer],default);
            }),
            ("SQL reserves a QR before printing and rejects a different owner on either database",async()=> {
                var fields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>()
                    .Add("УникКод","TEST-QR-RESERVE");
                var unit=roll! with{LabelFields=fields};
                var job=await local.GetOrCreateJobAsync("qr/reserved",MarkerId.Roll,unit,default);
                await Fails<InvalidOperationException>(()=>local.GetOrCreateJobAsync("qr/collision",MarkerId.Roll,unit with{Number="002122"},default));
                Check((await local.GetOrCreateJobAsync("qr/reserved",MarkerId.Roll,unit,default)).Id==job.Id,
                    "A repeated request did not reuse its QR reservation.");
                var row=await PendingAsync(local,job.Id);
                await remote.WriteJobsAsync([row],default);
                var duplicate=row with{StationId="second-station",Job=job with{
                    Id=Guid.NewGuid(),RequestKey="other-qr",Unit=unit with{Number="002123"}
                }};
                await Fails<InvalidOperationException>(()=>remote.WriteJobsAsync([duplicate],default));
                Check((await ReadRemoteAsync(ms,duplicate.Job.Id)).Count==0,"A conflicting QR reached the replica.");
                await local.SetJobStageAsync(job.Id,JobStage.Printed,null,default);
                await local.SetJobStageAsync(job.Id,JobStage.Uncertain,"Test retry",default);
                var retry=await local.CreateApplicationRetryAsync(job.Id,default);
                var retryRow=await PendingAsync(local,retry.Id);
                var updated=await PendingAsync(local,job.Id);
                await remote.WriteJobsAsync([updated,retryRow],default);
                await local.AcknowledgeAsync([updated,retryRow],default);
            }),
            ("QR sent flag changes only after applied result is committed remotely",async()=> {
                var origin=await local.GetUnitAsync(UnitKind.Roll,"034827",default);
                var labelFields=(origin.LabelFields??System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>())
                    .SetItem("УникКод","TEST-QR-001");
                var target=origin with{LabelFields=labelFields};
                var job=await local.GetOrCreateJobAsync("qr/ack-test",MarkerId.Roll,target,default);
                await local.SetJobStageAsync(job.Id,JobStage.Printed,null,default);
                await using(var c=new SqlConnection(pg)) {
                    await c.OpenAsync();
                    using var q=new SqlCommand("SELECT qr_code,sent FROM marking.print_jobs WHERE id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    await using var r=await q.ExecuteReaderAsync();
                    Check(await r.ReadAsync()&&r.IsDBNull(0)&&!r.GetBoolean(1),"QR was finalized before application.");
                }
                await local.SetJobStageAsync(job.Id,JobStage.Applied,null,default);
                var applied=await PendingAsync(local,job.Id);
                await using(var c=new SqlConnection(pg)) {
                    await c.OpenAsync();
                    using var q=new SqlCommand("SELECT qr_code,sent FROM marking.print_jobs WHERE id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    await using var r=await q.ExecuteReaderAsync();
                    Check(await r.ReadAsync()&&r.GetString(0)=="TEST-QR-001"&&!r.GetBoolean(1),"Applied QR must remain pending locally.");
                }
                await remote.WriteJobsAsync([applied],default);
                await using(var c=new SqlConnection(ms)) {
                    await c.OpenAsync();using var q=new SqlCommand("SELECT QrCode FROM marking.StationPrintJobs WHERE Id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    Check((string?)await q.ExecuteScalarAsync()=="TEST-QR-001","Remote QR not saved.");
                }
                await local.AcknowledgeAsync([applied],default);
                await using(var c=new SqlConnection(pg)) {
                    await c.OpenAsync();using var q=new SqlCommand("SELECT sent FROM marking.print_jobs WHERE id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    Check((bool)await q.ExecuteScalarAsync()!,"QR sent flag was not acknowledged.");
                }
                await remote.WriteJobsAsync([applied],default);
            }),
            ("Roll manual application is durable, confirmed and replicated once",async()=> {
                string request="line-roll/manual-confirm";
                await local.AcceptRequestAsync(request,default);
                await local.SetRequestStageAsync(request,RequestStage.Uncertain,default);
                var origin=await local.GetUnitAsync(UnitKind.Roll,"034827",default);
                var fields=(origin.LabelFields??System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>())
                    .SetItem("QREnabled","1").SetItem("УникКод","MANUAL-QR-98234");
                var unit=origin with{LabelFields=fields};
                var job=await local.GetOrCreateJobAsync(request,MarkerId.Roll,unit,default);
                await Fails<InvalidOperationException>(()=>local.ConfirmManualRollAppliedAsync(job.Id,default));
                await local.SetJobStageAsync(job.Id,JobStage.Printed,null,default);
                await local.SetJobStageAsync(job.Id,JobStage.Uncertain,"No physical application confirmation",default);
                Check((await local.ReadRollRecoveriesAsync(default)).Any(x=>x.JobId==job.Id&&x.QrCode=="MANUAL-QR-98234"),
                    "An uncertain printed QR cannot be found for manual confirmation.");
                Check(!(await local.ReadHistoryAsync(default)).Any(x=>x.Id==job.Id),"Unconfirmed manual application appeared in production.");
                await local.ConfirmManualRollAppliedAsync(job.Id,default);
                Check((await local.ReadHistoryAsync(default)).Any(x=>x.Id==job.Id&&x.Stage==JobStage.Applied),"Confirmed manual application did not appear in production.");
                await Fails<InvalidOperationException>(()=>local.ConfirmManualRollAppliedAsync(job.Id,default));
                Check(!(await local.ReadRollRecoveriesAsync(default)).Any(x=>x.JobId==job.Id),"Confirmed manual label was still offered.");
                await using(var c=new SqlConnection(pg)) {
                    await c.OpenAsync();
                    using(var q=new SqlCommand("SELECT stage,manual_applied,qr_code,sent FROM marking.print_jobs WHERE id=@id",c)) {
                        q.Parameters.AddWithValue("@id",job.Id);
                        await using var row=await q.ExecuteReaderAsync();
                        Check(await row.ReadAsync()&&row.GetInt32(0)==(int)JobStage.Applied&&row.GetBoolean(1)&&
                            row.GetString(2)=="MANUAL-QR-98234"&&!row.GetBoolean(3),"Local manual confirmation was not durable or was sent early.");
                    }
                    using var q2=new SqlCommand("SELECT stage FROM marking.requests WHERE request_key=@key",c);
                    q2.Parameters.AddWithValue("@key",request);
                    Check(Convert.ToInt32(await q2.ExecuteScalarAsync())==(int)RequestStage.Completed,
                        "The resolved production request was not completed.");
                }
                var pending=await PendingAsync(local,job.Id);
                Check(pending.ManualApplied,"Manual audit flag missing from local outbox.");
                await remote.WriteJobsAsync([pending],default);
                await local.AcknowledgeAsync([pending],default);
                await remote.WriteJobsAsync([pending],default);
                await using(var c=new SqlConnection(ms)) {
                    await c.OpenAsync();using var q=new SqlCommand("SELECT QrCode,ManualApplied FROM marking.StationPrintJobs WHERE Id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    await using var row=await q.ExecuteReaderAsync();
                    Check(await row.ReadAsync()&&row.GetString(0)=="MANUAL-QR-98234"&&row.GetBoolean(1),
                        "Remote manual label was not committed idempotently.");
                }
                await using(var c=new SqlConnection(pg)) {
                    await c.OpenAsync();using var q=new SqlCommand("SELECT sent FROM marking.print_jobs WHERE id=@id",c);
                    q.Parameters.AddWithValue("@id",job.Id);
                    Check((bool)await q.ExecuteScalarAsync()!,"Local sent flag did not follow the remote commit.");
                }
            }),
            ("Old versions never regress a remote result",async()=> {
                var job=await local.GetOrCreateJobAsync("out-of-order",MarkerId.Roll,roll!,default);
                var older=await PendingAsync(local,job.Id);
                await local.SetJobStageAsync(job.Id,JobStage.Applied,null,default);
                var newer=await PendingAsync(local,job.Id);
                await remote.WriteJobsAsync([newer],default);await remote.WriteJobsAsync([older],default);
                var stored=await ReadRemoteAsync(ms,job.Id);
                Check(stored.Stage==(int)JobStage.Applied&&stored.Version==newer.Version,"An older state overwrote a completed result.");
                await local.AcknowledgeAsync([newer],default);
            }),
            ("Frozen data conflicts stop synchronization",async()=> {
                var job=await local.GetOrCreateJobAsync("conflict",MarkerId.Roll,roll!,default);
                var row=await PendingAsync(local,job.Id);await remote.WriteJobsAsync([row],default);
                var changed=row with{Job=row.Job with{Unit=row.Job.Unit with{LengthMetres=123}}};
                await Fails<SqlException>(()=>remote.WriteJobsAsync([changed],default));
                Check((await local.ReadPendingAsync(100,default)).Any(r=>r.Job.Id==job.Id),"A rejected record was acknowledged.");
                await local.AcknowledgeAsync([row],default);
            }),
            ("Station identity cannot be silently reassigned",async()=> {
                await using var other=new LocalSqlRepository(pg,"different-station",48);
                await Fails<InvalidOperationException>(async()=>{await other.PingAsync(default);});
                Check(await local.PingAsync(default),"Station identity was changed.");
            }),
            ("An uncached requested unit is fetched explicitly",async()=> {
                await Fails<ReferenceDataUnavailableException>(async()=>{await local.GetUnitAsync(UnitKind.Roll,"999999",default);});
                await using(var c=new SqlConnection(ms)) {
                    await c.OpenAsync();using var q=new SqlCommand("INSERT marking.Units(Kind,UnitNumber,ProductCode,LengthMetres,RollCount) VALUES(0,N'999999',N'100241',400,0)",c);
                    await q.ExecuteNonQueryAsync();
                }
                await local.CacheAsync(await remote.ReadReferencesAsync([],1,local.GetReferenceDemand(),default),default);
                Check((await local.GetUnitAsync(UnitKind.Roll,"999999",default)).LengthMetres==400,"Requested unit remained outside the cache.");
            }),
            ("MXL fields survive offline storage, cache refresh and replication",async()=> {
                var values=LabelChecks.Values();foreach(string field in new[]{"Номенклатура","ДатаВыпускаБезВека","НомерПартии"})values.Remove(field);
                await using var c=new SqlConnection(ms);await c.OpenAsync();
                using(var q=new SqlCommand("UPDATE marking.Units SET LabelFieldsJson=@json WHERE Kind=0 AND UnitNumber=N'034827'",c)) {
                    q.Parameters.AddWithValue("@json",JsonSerializer.Serialize(values));await q.ExecuteNonQueryAsync();
                }
                var extended=new MsSqlRemoteStore(ms,true);Check(await extended.PingAsync(default),"Label fields schema not detected.");
                await local.CacheAsync(await extended.ReadReferencesAsync(["100241"],100,new([],[]),default),default);
                var first=await local.GetUnitAsync(UnitKind.Roll,"034827",default);
                Check(first.LabelFields?["УникКод"]==values["УникКод"],"Label fields missing from local SQL cache.");
                var job=await local.GetOrCreateJobAsync("mxl/offline",MarkerId.Roll,first,default);
                values["УникКод"]="CHANGED-AFTER-JOB-WAS-FROZEN";
                using(var q=new SqlCommand("UPDATE marking.Units SET LabelFieldsJson=@json WHERE Kind=0 AND UnitNumber=N'034827'",c)) {
                    q.Parameters.AddWithValue("@json",JsonSerializer.Serialize(values));await q.ExecuteNonQueryAsync();
                }
                await local.CacheAsync(await extended.ReadReferencesAsync(["100241"],100,new([],[]),default),default);
                var second=await local.GetOrCreateJobAsync("mxl/offline",MarkerId.Roll,await local.GetUnitAsync(UnitKind.Roll,"034827",default),default);
                Check(second.Unit.LabelFields!["УникКод"]==job.Unit.LabelFields!["УникКод"],"A cache refresh changed the frozen QR.");
                var pending=await PendingAsync(local,job.Id);await extended.WriteJobsAsync([pending],default);await extended.WriteJobsAsync([pending],default);
                using(var q=new SqlCommand("SELECT UnitJson FROM marking.StationPrintJobs WHERE Id=@id",c)) {
                    q.Parameters.AddWithValue("@id",job.Id);string saved=(string)(await q.ExecuteScalarAsync())!;
                    Check(JsonSerializer.Deserialize<UnitData>(saved,WireJson.Options)!.LabelFields!["УникКод"]==job.Unit.LabelFields["УникКод"],"Replicated label data changed.");
                }
                await local.AcknowledgeAsync([pending],default);
            })
        };
        cases=cases.Concat(new (string,Func<Task>)[]{("Prepared PNG/PRN survive restart and cannot be overwritten",async()=> {
            var unit=await local.GetUnitAsync(UnitKind.Roll,"034827",default);
            var job=await local.GetOrCreateJobAsync("archive-preview",MarkerId.Roll,unit,default);
            var artifact=PreviewChecks.Sample(job);
            await local.SaveArtifactAsync(artifact,default);await local.SaveArtifactAsync(artifact,default);
            await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
            var restored=await restarted.ReadArtifactAsync(job.Id,default);
            Check(restored is not null&&restored.SameAs(artifact),"Restart changed the exact print archive.");
            var changed=PrintArtifact.Create(job,new PreparedPrint([9,8,7]));
            await Fails<InvalidDataException>(()=>local.SaveArtifactAsync(changed,default));
            Check((await restarted.ReadArtifactAsync(job.Id,default))!.SameAs(artifact),"Conflicting save replaced the frozen PNG/PRN.");
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("Local Express least privilege, repeat setup and sequence monotonicity",async()=> {
            await using var app=new SqlConnection(pg);await app.OpenAsync();
            using(var q=new SqlCommand("SELECT IS_SRVROLEMEMBER('sysadmin'),IS_MEMBER('db_owner'),HAS_PERMS_BY_NAME('marking.print_artifacts','OBJECT','UPDATE'),HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE')",app)) {
                await using var reader=await q.ExecuteReaderAsync();Check(await reader.ReadAsync()&&Enumerable.Range(0,4).All(i=>reader.GetInt32(i)==0),"Application login has excessive rights.");
            }
            using(var denied=new SqlCommand("UPDATE marking.print_artifacts SET prn=0x01",app))await Fails<SqlException>(async()=>{await denied.ExecuteNonQueryAsync();});
            long before=await local.NextSequenceAsync(default);
            await using(var admin=new SqlConnection(Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!)) {
                await admin.OpenAsync();using var repeat=new SqlCommand(await File.ReadAllTextAsync(Path.Combine(root,"sql/009-mssql-local.sql")),admin);await repeat.ExecuteNonQueryAsync();
            }
            Check(await local.NextSequenceAsync(default)>before,"Repeat schema reset the sequence.");
            Check((await local.ReadHistoryAsync(default)).Length>0,"Repeat schema lost history.");
            var concurrent=await Task.WhenAll(Enum.GetValues<MarkerId>().Select(m=>local.GetOrCreateJobAsync("three-markers",m,roll!,default)));
            Check(concurrent.Select(j=>j.Sequence).Distinct().Count()==3,"Three marker sequences collide.");
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("ERP char/nchar article cache refresh and offline selection",async()=> {
            var erp=new ErpArticleSource(ms);
            await using(var c=new SqlConnection(ms)) {
                await c.OpenAsync();using var q=new SqlCommand(@"INSERT dbo.BF_LabelData(ProductCode,ProductEKN,BatchNumber,BatchDate,ProductCategory,ProductMark,ProductType,Mass1sqm,QREnabled,QRSiteAddress,QRManufacturer,EANCodeSingle,ProductMaterialEN,QRErrorCorrection)
VALUES('00001234','001234',42,'2026-10-16',N'ТЕСТ',N'МАРКА',N'ТИП','4,0',1,'test.invalid','00','4601234567893',N'Unicode ✓',N'H')",c);await q.ExecuteNonQueryAsync();
            }
            var record=(await erp.ReadArticleAsync("001234",default))!;
            Check(record.Code=="001234"&&record.Value("ProductMark")=="МАРКА"&&record.Value("ProductMaterialEN")=="Unicode ✓"&&record.Value("StandartNotify") is null,"ERP padding, Unicode or NULL values changed.");
            var settings=new EquipmentOptions{ErpArticles=new(){Enabled=true,OfflineQr=new(){QRRandomLength=4}}};
            var state=new RuntimeState(settings);var repository=new ArticleProductionRepository(local,local,erp,settings,state);
            await repository.GetProductAsync(record.Code,default);
            var unit=await repository.GetUnitAsync(UnitKind.Roll,"000007",default);
            var frozen=await repository.GetOrCreateJobAsync("erp-frozen",MarkerId.Roll,unit,default);
            await using(var c=new SqlConnection(Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!)) {
                await c.OpenAsync();await using var q=new SqlCommand("UPDATE dbo.LabelData SET local_fields=N'{"+"\"Бригада\":\"2\""+"}' WHERE [ProductCode]='00001234'",c);await q.ExecuteNonQueryAsync();
            }
            await using(var c=new SqlConnection(ms)) {
                await c.OpenAsync();using var q=new SqlCommand("UPDATE dbo.BF_LabelData SET Mass1sqm='5,0',StandartNotify=NULL,QRErrorCorrection=N'L',EANCodeSingle='012345678901',EANCodeGroup='460123456789' WHERE ProductCode='00001234'",c);await q.ExecuteNonQueryAsync();
            }
            await repository.GetProductAsync(record.Code,default);
            var refreshed=(await local.ReadArticleAsync(record.Code,default))!;
            Check(refreshed.Value("Mass1sqm")=="5,0","Online reselect did not upsert the article.");
            Check(refreshed.Value("EANCodeSingle")=="0123456789012"&&refreshed.Value("EANCodeGroup")=="4601234567893",
                "ERP refresh did not store complete EANs for both package types.");
            var unavailable=new SqlConnectionStringBuilder(ms){DataSource="localhost,1",ConnectTimeout=1};
            await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
            var offline=new ArticleProductionRepository(restarted,restarted,new ErpArticleSource(unavailable.ConnectionString),settings,state);
            await offline.GetProductAsync(record.Code,default);
            var next=await offline.GetUnitAsync(UnitKind.Roll,"000008",default);
            Check(next.LabelFields!["Масса1квм"]=="5,0"&&next.LabelFields["Бригада"]=="2"&&state.Snapshot().Article!.Offline,"Restart/offline selection lost ERP or local values.");
            Check(next.LabelFields!["QRErrorCorrection"]=="L"&&frozen.Unit.LabelFields!["QRErrorCorrection"]=="H","ERP QR protection did not persist offline or changed a frozen job.");
            Check(frozen.Unit.LabelFields!["Масса1квм"]=="4,0","ERP refresh changed historical job data.");
            Check(next.LabelFields!["УникКод"].StartsWith("test.invalid00",StringComparison.Ordinal)&&next.LabelFields["УникКод"].Length==27,"Actual SQL offline selection did not produce autonomous QR.");
            var offlineJob=await offline.GetOrCreateJobAsync("erp-offline-qr",MarkerId.Roll,next,default);
            await using var restoredJobs=new LocalSqlRepository(pg,"ci-station",48);
            var reloaded=await restoredJobs.GetOrCreateJobAsync("erp-offline-qr",MarkerId.Roll,next with{LabelFields=next.LabelFields.SetItem("УникКод","must-not-replace-frozen-code")},default);
            Check(reloaded.Unit.LabelFields!["УникКод"]==offlineJob.Unit.LabelFields!["УникКод"],"SQL restart/retry replaced the generated QR.");
            await using(var c=new SqlConnection(ms)) {
                await c.OpenAsync();using var q=new SqlCommand("INSERT dbo.BF_LabelData(ProductCode,ProductEKN) VALUES('DIFFERNT','001234')",c);await q.ExecuteNonQueryAsync();
            }
            await Fails<InvalidDataException>(async()=>{await repository.GetProductAsync(record.Code,default);});
        }),("Remote labeldata lookup is exact, parameterized and rejects duplicate rows",async()=> {
            await using(var c=new SqlConnection(ms)) {
                await c.OpenAsync();
                using(var view=new SqlCommand("CREATE OR ALTER VIEW dbo.labeldata AS SELECT * FROM dbo.BF_LabelData",c))await view.ExecuteNonQueryAsync();
                using var rows=new SqlCommand(@"INSERT dbo.BF_LabelData(ProductCode,ProductEKN,BatchNumber,BatchDate,ProductCategory)
VALUES('00002222','002222',51,'2026-10-18',N'Нужный продукт'),('00003333','003333',52,'2026-10-18',N'Другой продукт'),('00004444','004444',53,'2026-10-18',N'Дубль 1'),('00004444','004444',54,'2026-10-18',N'Дубль 2'),('00005555',N'АБ12-345',55,'2026-10-18',N'EKN из восьми символов')",c);
                await rows.ExecuteNonQueryAsync();
            }
            var source=new ErpArticleSource(ms,"dbo.labeldata");
            var row=await source.ReadArticleAsync("002222",default);
            Check(row?.Code=="002222" && row.Product().Batch=="51","labeldata returned an unrelated row.");
            Check(await source.ReadArticleAsync("005555",default) is null,"A missing code returned the whole ERP table.");
            Check(await source.ReadArticleAsync("A'B234",default) is null,"A quoted product code was interpreted as SQL.");
            Check((await source.ReadArticleAsync("АБ12-345",default))?.Product().Batch=="55","An eight-character Unicode EKN was truncated or converted.");
            await Fails<InvalidDataException>(async()=>{await source.ReadArticleAsync("004444",default);});
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("Local equipment settings survive restart with the restricted runtime login",async()=> {
            // Reproduce the existing v0.2.0 schema in the already guarded, isolated CI database.
            await using(var admin=new SqlConnection(Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!)) {
                await admin.OpenAsync();using var drop=new SqlCommand("IF EXISTS(SELECT 1 FROM marking.equipment_settings) THROW 51000,'Use a fresh equipment settings test database.',1; DROP TABLE marking.equipment_settings;",admin);
                await drop.ExecuteNonQueryAsync();
                await Fails<EquipmentSettingsSchemaException>(async()=>{await local.ReadEquipmentSettingsAsync(default);});
                using var upgrade=new SqlCommand(await File.ReadAllTextAsync(Path.Combine(root,"sql/010-local-equipment-settings.sql")),admin);await upgrade.ExecuteNonQueryAsync();
            }
            Check(await local.ReadEquipmentSettingsAsync(default) is null,"The isolated settings table was not initially empty.");
            var values=EquipmentSettingsChecks.Values(EquipmentSettingsChecks.Options(),31);
            var saved=await local.SaveEquipmentSettingsAsync(values,0,default);
            Check(saved.Revision==1&&saved.Values.Devices.Length==8,"Line number and all device addresses were not saved.");
            await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
            var loaded=(await restarted.ReadEquipmentSettingsAsync(default))!;
            Check(loaded.Revision==1&&loaded.Values.LineNumber==31&&loaded.Values.Devices.SequenceEqual(values.Devices),"A process restart lost connection settings.");
            await using var foreign=new LocalSqlRepository(pg,"other-station",48);
            await Fails<InvalidOperationException>(async()=>{await foreign.ReadEquipmentSettingsAsync(default);});
            await using var c=new SqlConnection(pg);await c.OpenAsync();
            await Fails<SqlException>(async()=>{using var q=new SqlCommand("DELETE marking.equipment_settings",c);await q.ExecuteNonQueryAsync();});
            Check((await local.ReadEquipmentSettingsAsync(default))!.Revision==1,"A denied delete damaged equipment settings.");
        }),("Equipment settings concurrency and repeat schema upgrade preserve one complete revision",async()=> {
            var options=EquipmentSettingsChecks.Options();
            async Task<bool> Attempt(int line) {
                try{await local.SaveEquipmentSettingsAsync(EquipmentSettingsChecks.Values(options,line),1,default);return true;}
                catch(EquipmentSettingsConflictException){return false;}
            }
            var writers=await Task.WhenAll(Attempt(32),Attempt(33));
            Check(writers.Count(ok=>ok)==1,"Two editors both overwrote the same settings revision.");
            var saved=(await local.ReadEquipmentSettingsAsync(default))!;
            Check(saved.Revision==2&&saved.Values.Devices.All(d=>d.IpAddress.StartsWith($"192.168.{saved.Values.LineNumber}.",StringComparison.Ordinal)),"A revision mixed the line number and addresses from two editors.");
            long before=await local.NextSequenceAsync(default);int history=(await local.ReadHistoryAsync(default)).Length;
            await using(var c=new SqlConnection(Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!)) {
                await c.OpenAsync();
                foreach(string file in new[]{"010-local-equipment-settings.sql","010-local-equipment-settings.sql","009-mssql-local.sql"}) {
                    using var q=new SqlCommand(await File.ReadAllTextAsync(Path.Combine(root,"sql",file)),c);await q.ExecuteNonQueryAsync();
                }
            }
            var after=(await local.ReadEquipmentSettingsAsync(default))!;
            Check(after.Revision==saved.Revision&&after.Values.LineNumber==saved.Values.LineNumber&&after.Values.Devices.SequenceEqual(saved.Values.Devices),"Repeat setup reset the saved line configuration.");
            Check(await local.NextSequenceAsync(default)>before&&(await local.ReadHistoryAsync(default)).Length==history,"The settings migration changed history or reset the sequence.");
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("Local article catalog exposes every row and column without truncation",async()=> {
            string admin=Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!;
            string full="{\"note\":\""+new string('Ж',16000)+" END\"}";
            await using var c=new SqlConnection(admin);await c.OpenAsync();
            using(var schema=new SqlCommand("ALTER TABLE dbo.LabelData ADD ExtraCatalogField nvarchar(max) NULL",c))await schema.ExecuteNonQueryAsync();
            try {
                using(var insert=new SqlCommand(@"DECLARE @i int=0;
WHILE @i<235 BEGIN
 INSERT dbo.LabelData(ProductCode,cached_utc,local_fields,ExtraCatalogField)
 VALUES(RIGHT('00000000'+CONVERT(varchar(8),@i),8),DATEADD(day,-100,SYSUTCDATETIME()),@fields,CASE WHEN @i=234 THEN @extra ELSE NULL END);
 SET @i=@i+1;
END",c)) {
                    insert.Parameters.Add("@fields",System.Data.SqlDbType.NVarChar,-1).Value=full;
                    insert.Parameters.Add("@extra",System.Data.SqlDbType.NVarChar,-1).Value=new string('Я',5000)+" END";
                    await insert.ExecuteNonQueryAsync();
                }
                var first=await local.ListArticlesAsync(0,100,default);
                var schemaColumns=new List<string>();
                using(var q=new SqlCommand("SELECT name FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.LabelData') ORDER BY column_id",c)) {
                    await using var r=await q.ExecuteReaderAsync();while(await r.ReadAsync())schemaColumns.Add(r.GetString(0));
                }
                Check(first.Columns.SequenceEqual(schemaColumns)&&first.Columns.Length==ArticleFields.All.Length+4,"Catalog omitted ERP, local or additional database columns.");
                int code=Array.IndexOf(first.Columns,"ProductCode"),fields=Array.IndexOf(first.Columns,"local_fields"),extra=Array.IndexOf(first.Columns,"ExtraCatalogField"),template=Array.IndexOf(first.Columns,"LabelTemplate");
                var all=new List<string?[]>();
                for(int offset=0;offset<first.Total;) {
                    var page=offset==0?first:await local.ListArticlesAsync(offset,100,default);
                    Check(page.Total==first.Total&&page.Offset==offset&&page.Columns.SequenceEqual(first.Columns),"Catalog lost its total or schema across rows beyond the first 100.");
                    Check(page.Rows.Length>0,"Catalog did not advance through a large row payload.");
                    all.AddRange(page.Rows);offset+=page.Rows.Length;
                }
                var commands=new OperatorCommands(new RuntimeState(new EquipmentOptions()),local,[],catalog:local);
                var reply=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:0,PageSize:100),default);
                Check(reply.Accepted&&reply.Articles?.Total==first.Total&&JsonSerializer.SerializeToUtf8Bytes(reply,WireJson.Options).Length<=PipeWire.MaximumFrame,"Wide local article rows broke the IPC frame or were hidden.");
                int ekn=Array.IndexOf(first.Columns,"ProductEKN");
                Check(all.Count==first.Total&&all.Select(r=>(Ekn:r[ekn],Legacy:r[ekn] is null?r[code]:null)).Distinct().Count()==all.Count,"Catalog skipped or duplicated local rows.");
                var last=all.Single(r=>r[code]=="00000234");
                Check(last[fields]==full&&last[extra]==new string('Я',5000)+" END"&&last[template] is null,"Full Unicode values, NULL or incomplete expired rows were lost.");
                Check(all.Any(r=>r[code]=="00000000"),"Catalog dropped leading zeroes or filtered an unselected local article.");
                await Fails<ArgumentOutOfRangeException>(()=>local.ListArticlesAsync(-1,100,default));
            } finally {
                using var cleanup=new SqlCommand("DELETE dbo.LabelData WHERE ProductCode BETWEEN N'00000000' AND N'00000234'; ALTER TABLE dbo.LabelData DROP COLUMN ExtraCatalogField;",c);
                await cleanup.ExecuteNonQueryAsync();
            }
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{
            ("Remote connection check uses the configured ERP table/view and validates its columns",async()=> {
                await using var c=new SqlConnection(ms);await c.OpenAsync();
                using(var view=new SqlCommand("CREATE OR ALTER VIEW dbo.ConnectionProbeErp AS SELECT * FROM dbo.BF_LabelData",c))await view.ExecuteNonQueryAsync();
                Check(await new MsSqlRemoteStore(ms,false,true,"dbo.ConnectionProbeErp").PingAsync(default),"Configured ERP view was rejected.");
                Check(!await new MsSqlRemoteStore(ms,false,true,"dbo.ConnectionProbeMissing").PingAsync(default),"Missing configured ERP source fell back to BF_LabelData.");
                using(var view=new SqlCommand("CREATE OR ALTER VIEW dbo.ConnectionProbeBad AS SELECT ProductCode FROM dbo.BF_LabelData",c))await view.ExecuteNonQueryAsync();
                await Fails<SqlException>(async()=>{await new MsSqlRemoteStore(ms,false,true,"dbo.ConnectionProbeBad").PingAsync(default);});
                bool invalid=false;try{_ = new MsSqlRemoteStore(ms,false,true,"dbo.X; DROP TABLE dbo.BF_LabelData");}catch(ArgumentException){invalid=true;}
                Check(invalid,"ERP identifier was not validated.");
            }),
            ("Local connection diagnostics are SELECT-only and never initialize a missing station",async()=> {
                var readOnly=new SqlConnectionStringBuilder(pg){UserID="packlabelling_ci_readonly",Password="CI_readonly_only_2026!"}.ConnectionString;
                var report=await SqlConnectionDiagnostics.ReadLocalAsync(readOnly,"ci-station",default);
                Check(report.ArticleColumns>=ArticleFields.All.Length+2,"Diagnostic missed local article fields.");
                await Fails<InvalidOperationException>(async()=>{await SqlConnectionDiagnostics.ReadLocalAsync(readOnly,"wrong-station",default);});
                var admin=Environment.GetEnvironmentVariable("PACKLABELLING_TEST_LOCAL_SQL_CONNECTION")!;
                await using var c=new SqlConnection(admin);await c.OpenAsync();
                using(var remove=new SqlCommand("SET XACT_ABORT ON; BEGIN TRANSACTION; DELETE marking.equipment_settings WHERE id=1; DELETE marking.station_settings WHERE id=1; COMMIT;",c))await remove.ExecuteNonQueryAsync();
                try {
                    await Fails<InvalidDataException>(async()=>{await SqlConnectionDiagnostics.ReadLocalAsync(readOnly,"ci-station",default);});
                    using var count=new SqlCommand("SELECT COUNT(*) FROM marking.station_settings",c);
                    Check(Convert.ToInt32(await count.ExecuteScalarAsync())==0,"Diagnostic initialized station identity.");
                } finally {
                    using var restore=new SqlCommand("INSERT marking.station_settings(id,station_id,schema_version) VALUES(1,N'ci-station',1)",c);
                    await restore.ExecuteNonQueryAsync();
                    if(report.Settings is {} saved) {
                        using var restoreSettings=new SqlCommand("INSERT marking.equipment_settings(id,line_number,devices_json,revision,updated_utc) VALUES(1,@line,@devices,@revision,@updated)",c);
                        restoreSettings.Parameters.AddWithValue("line",saved.Values.LineNumber);
                        restoreSettings.Parameters.AddWithValue("devices",JsonSerializer.Serialize(saved.Values.Devices,WireJson.Options));
                        restoreSettings.Parameters.AddWithValue("revision",saved.Revision);
                        restoreSettings.Parameters.AddWithValue("updated",saved.UpdatedUtc.UtcDateTime);
                        await restoreSettings.ExecuteNonQueryAsync();
                    }
                }
            })
        }).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[] {
            ("Application retries preserve frozen code, deduplicate and isolate pallet sides",async()=> {
                var product=new ProductData("RETRY","Test","B",new(2026,11,6));
                var fields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>().Add("УникКод","SAME-CODE-001");
                var unit=new UnitData(UnitKind.Pallet,"004321",product,0,24){LabelFields=fields};
                var first=await local.GetOrCreateJobAsync("retry-side-one",MarkerId.PalletSide1,unit,default);
                var other=await local.GetOrCreateJobAsync("retry-side-two",MarkerId.PalletSide2,unit,default);
                await local.SetJobStageAsync(other.Id,JobStage.Applied,null,default);
                await local.SetJobStageAsync(first.Id,JobStage.Printed,null,default);await local.SetJobStageAsync(first.Id,JobStage.Uncertain,"known failed apply",default);
                var retry=await local.CreateApplicationRetryAsync(first.Id,default);
                Check(retry.ApplicationAttempt==2&&retry.RetryRoot==first.Id&&LabelIdentity.UnitHash(retry.Unit)==LabelIdentity.UnitHash(unit),"Retry changed frozen data or identity.");
                await Fails<InvalidOperationException>(()=>local.CreateApplicationRetryAsync(first.Id,default));
                await local.SetJobStageAsync(retry.Id,JobStage.Printed,null,default);await local.SetJobStageAsync(retry.Id,JobStage.Uncertain,"second failed apply",default);
                var pending=(await local.ReadRollRecoveriesAsync(default)).Single(r=>r.JobId==retry.Id);
                Check(pending.Marker==MarkerId.PalletSide1&&pending.Attempts==2&&pending.QrCode=="SAME-CODE-001","Operator prompt lost side/count/code.");
                await local.ConfirmManualRollAppliedAsync(retry.Id,default);
                Check(!(await local.ReadRollRecoveriesAsync(default)).Any(r=>r.JobId==first.Id||r.JobId==retry.Id),"Resolved retry left the parent pending.");
                await Fails<InvalidOperationException>(()=>local.CreateApplicationRetryAsync(retry.Id,default));
            }),

        }).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("A reissued roll retry confirms only the new request in SQL",async()=> {
            const string previous="roll-line/test-reissue/pc/40", next="roll-line/test-reissue/pc/41", qr="SAME-CODE-ROLL-REISSUE";
            var product=new ProductData("100241","Test","B",new(2026,11,6));
            var fields=System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>()
                .Add("УникКод",qr).Add(ManualArticles.LineRequestKey,previous);
            var unit=new UnitData(UnitKind.Roll,"003809",product,0,0){LabelFields=fields};
            await local.AcceptRequestAsync(previous,default,unit.Number);
            await local.SetRequestStageAsync(previous,RequestStage.Uncertain,default);
            var first=await local.GetOrCreateJobAsync(previous,MarkerId.Roll,unit,default);
            await local.SetJobStageAsync(first.Id,JobStage.Printed,null,default);
            await local.SetJobStageAsync(first.Id,JobStage.Uncertain,"known failed apply",default);
            const string wrongRoll="roll-line/test-reissue/pc/42";
            await local.AcceptRequestAsync(wrongRoll,default,"003810");
            await Fails<InvalidOperationException>(()=>local.CreateApplicationRetryAsync(first.Id,default,wrongRoll));
            await local.AcceptRequestAsync(next,default,unit.Number);
            var retry=await local.CreateApplicationRetryAsync(first.Id,default,next);
            Check((await local.ReadRequestAsync(next,default))?.Stage==RequestStage.Running&&
                retry.Unit.LabelFields!["УникКод"]==qr,"The retry lost its QR or did not claim the new request.");
            await local.SetJobStageAsync(retry.Id,JobStage.Printed,null,default);
            await local.SetJobStageAsync(retry.Id,JobStage.Uncertain,"second failed apply",default);
            var pending=(await local.ReadRollRecoveriesAsync(default)).Single(r=>r.JobId==retry.Id);
            Check(pending.LineRequestKey==next&&pending.QrCode==qr,"Recovery lost its new line request or frozen QR.");
            await local.ConfirmManualRollAppliedAsync(retry.Id,default);
            Check((await local.ReadRequestAsync(next,default))?.Stage==RequestStage.Completed&&
                (await local.ReadRequestAsync(previous,default))?.Stage==RequestStage.Uncertain,"Manual confirmation targeted the wrong request.");
        })}).ToArray();
        cases=cases.Concat(new (string,Func<Task>)[]{("Logistics code and independent caption survive SQL restart and repeat",async()=> {
            var unit=LogisticsCode.Bind(LogisticsCodeChecks.Unit(),LogisticsCodeChecks.Options());
            var saved=await local.GetOrCreateJobAsync("logistics-durable",MarkerId.PalletSide1,unit,default);
            await using var restarted=new LocalSqlRepository(pg,"ci-station",48);
            var changed=unit with{LabelFields=unit.LabelFields!.SetItem(LogisticsCode.PayloadField,new string('9',48)).SetItem(LogisticsCode.CaptionField,"must-not-replace")};
            var same=await restarted.GetOrCreateJobAsync("logistics-durable",MarkerId.PalletSide1,changed,default);
            Check(same.Id==saved.Id&&same.Sequence==saved.Sequence&&same.Unit.LabelFields![LogisticsCode.PayloadField]==unit.LabelFields![LogisticsCode.PayloadField]&&same.Unit.LabelFields[LogisticsCode.CaptionField]==unit.LabelFields[LogisticsCode.CaptionField],"SQL retry changed the frozen logistics code, caption or sequence.");
            var side2=await restarted.GetOrCreateJobAsync("logistics-durable-side2",MarkerId.PalletSide2,same.Unit,default);
            Check(side2.Unit.LabelFields![LogisticsCode.PayloadField]==saved.Unit.LabelFields![LogisticsCode.PayloadField],"Second pallet side received a different logistics code.");
        })}).ToArray();
        foreach(var(name,run) in cases) {
            try { await run();Console.WriteLine("PASS DB "+name); }
            catch(Exception ex) { failed++;Console.WriteLine("FAIL DB "+name+": "+ex.Message); }
        }
        return failed;
    }
    private static async Task<ReplicatedPrintJob> PendingAsync(LocalSqlRepository local,Guid id)=>(await local.ReadPendingAsync(1000,default)).Single(r=>r.Job.Id==id);
    private static async Task Eventually(Func<Task<bool>> test) {
        using var deadline=new CancellationTokenSource(15000);
        while(!await test())await Task.Delay(50,deadline.Token);
    }
    private static async Task<(int Count,int Stage,long Version)> ReadRemoteAsync(string connectionString,Guid id) {
        await using var c=new SqlConnection(connectionString);await c.OpenAsync();
        using var q=new SqlCommand("SELECT Stage,SourceRevision FROM marking.StationPrintJobs WHERE Id=@id",c);
        q.Parameters.AddWithValue("@id",id);await using var r=await q.ExecuteReaderAsync();
        int count=0,stage=-1;long version=0;
        while(await r.ReadAsync()){count++;stage=r.GetInt32(0);version=r.GetInt64(1);}
        return(count,stage,version);
    }
    private static async Task InitializeAsync(string root,string pg,string ms) {
        var master=new SqlConnectionStringBuilder(ms){InitialCatalog="master",ConnectTimeout=2};
        await WaitReadyAsync(async ct=>{await using var c=new SqlConnection(master.ConnectionString);await c.OpenAsync(ct);});
        await using(var c=new SqlConnection(master.ConnectionString)) {
            await c.OpenAsync();using var q=new SqlCommand("IF DB_ID(N'packlabelling_tests') IS NULL CREATE DATABASE [packlabelling_tests]",c);await q.ExecuteNonQueryAsync();
        }
        var localMaster=new SqlConnectionStringBuilder(pg){InitialCatalog="master",ConnectTimeout=2};
        await WaitReadyAsync(async ct=>{await using var c=new SqlConnection(localMaster.ConnectionString);await c.OpenAsync(ct);});
        await using(var c=new SqlConnection(localMaster.ConnectionString)) {
            await c.OpenAsync();using var q=new SqlCommand("IF DB_ID(N'packlabelling_local_tests') IS NULL CREATE DATABASE [packlabelling_local_tests]; ALTER DATABASE [packlabelling_local_tests] SET DELAYED_DURABILITY=DISABLED",c);await q.ExecuteNonQueryAsync();
        }
        await using(var c=new SqlConnection(pg)) {
            await c.OpenAsync();await using var q=new SqlCommand(await File.ReadAllTextAsync(Path.Combine(root,"sql/009-mssql-local.sql")),c);await q.ExecuteNonQueryAsync();
            await q.ExecuteNonQueryAsync(); // repeat must not reset jobs or sequence
            await using var count=new SqlCommand("SELECT COUNT(*) FROM marking.print_jobs",c);
            Check(Convert.ToInt64(await count.ExecuteScalarAsync())==0,"Use a fresh local SQL test database; existing print jobs are never deleted by the checks.");
            await using var grant=new SqlCommand(@"IF SUSER_ID(N'packlabelling_ci_app') IS NULL CREATE LOGIN packlabelling_ci_app WITH PASSWORD='CI_application_only_2026!',CHECK_POLICY=OFF;
IF DATABASE_PRINCIPAL_ID(N'packlabelling_ci_app') IS NULL CREATE USER packlabelling_ci_app FOR LOGIN packlabelling_ci_app;
ALTER ROLE packlabelling_runtime ADD MEMBER packlabelling_ci_app;",c);await grant.ExecuteNonQueryAsync();
            using var readerGrant=new SqlCommand(@"IF SUSER_ID(N'packlabelling_ci_readonly') IS NULL CREATE LOGIN packlabelling_ci_readonly WITH PASSWORD='CI_readonly_only_2026!',CHECK_POLICY=OFF;
IF DATABASE_PRINCIPAL_ID(N'packlabelling_ci_readonly') IS NULL CREATE USER packlabelling_ci_readonly FOR LOGIN packlabelling_ci_readonly;
GRANT SELECT ON SCHEMA::marking TO packlabelling_ci_readonly;
GRANT SELECT ON OBJECT::dbo.LabelData TO packlabelling_ci_readonly;
GRANT VIEW DEFINITION ON OBJECT::marking.job_sequence TO packlabelling_ci_readonly;",c);
            await readerGrant.ExecuteNonQueryAsync();
        }
        await using(var c=new SqlConnection(ms)) {
            await c.OpenAsync();
            foreach(string file in new[]{"001-schema.sql","002-example-data.sql","004-mssql-station-replica.sql","005-mssql-label-fields.sql","008-mssql-erp-bench.sql"}) {
                using var q=new SqlCommand(await File.ReadAllTextAsync(Path.Combine(root,"sql",file)),c);await q.ExecuteNonQueryAsync();
            }
            using var count=new SqlCommand("SELECT COUNT(*) FROM marking.StationPrintJobs",c);
            Check(Convert.ToInt64(await count.ExecuteScalarAsync())==0,"Use a fresh MS SQL test database; existing results are never deleted by the checks.");
        }
    }
    private static async Task WaitReadyAsync(Func<CancellationToken,Task> open) {
        using var deadline=new CancellationTokenSource(180000);
        while(true) {
            try { await open(deadline.Token);return; }
            catch(Exception) when(!deadline.IsCancellationRequested) { await Task.Delay(1000,deadline.Token); }
        }
    }
    private sealed class SwitchableRemote(IRemoteProductionStore inner) : IRemoteProductionStore {
        public volatile bool Online;
        public Task<bool> PingAsync(CancellationToken ct)=>Online?inner.PingAsync(ct):throw new IOException("Injected remote disconnection.");
        public Task WriteJobsAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct)=>Online?inner.WriteJobsAsync(records,ct):throw new IOException("Injected remote disconnection.");
        public Task<ReferenceBatch> ReadReferencesAsync(IReadOnlyList<string> codes,int limit,ReferenceDemand demand,CancellationToken ct)=>inner.ReadReferencesAsync(codes,limit,demand,ct);
    }
}




