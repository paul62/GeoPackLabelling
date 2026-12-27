using System.Buffers.Binary;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

var cases=new (string,Func<Task>)[] {
    ("Standalone batch copying is disabled and printing requires a batch",BatchPolicyChecks.CopyOnly),
    ("Local SQL reconnects without replay and history failure does not disable marking",SqlOutageChecks.Run),
    ("Custom ERP substitutions combine constants and dependencies without mutating fields and reject missing/cyclic input",SubstitutionFieldChecks.ConstantsDependenciesAndMissingFields),
    ("Physical CPU RUN/STOP stays independent from the FB link and stale/unknown modes never become STOP",PlcCpuChecks.IndependentCpuMode),
    ("CPU transitions retain their answer code without poll spam and protocol errors remain independent",PlcCpuChecks.TransitionsAndProtocolFailure),
    ("Shared template storage preserves 1C bytes, survives application moves and rejects overwrite conflicts",TemplateStorageChecks.SharedMigration),
    ("Template import preserves names and replaces an existing file only after confirmation",TemplateStorageChecks.ImportPreservesName),
    ("Shared data profiles migrate independently of printer geometry and retain template references",SharedDataProfileChecks.CatalogAndMigration),
    ("Offline articles choose their layouts with shared scoped substitutions and require assignments",SharedDataProfileChecks.SharedProfileInProduction),
    ("Roll and pallet templates use independent reusable binding sets",SharedDataProfileChecks.SeparateRollAndPalletBindings),
    ("Named templates use adjacent bindings, independent media and optional ERP text",SharedDataProfileChecks.BindingsBesideTemplate),
    ("ERP QR protection overrides the profile without changing its fallback and rejects invalid levels",SharedDataProfileChecks.ErpQrProtection),
    ("Preview printing permits white hardware margins and rejects clipped content or wrong paper",PreviewPrintChecks.HardwareMarginsAndWrongMedia),
    ("Visual MXL bindings preserve 1C source bytes, hit regions and legacy profile compatibility",MxlBindingChecks.GeometryAndCompatibility),
    ("Visual MXL bindings persist through settings and resolve in preview and production",MxlBindingChecks.ProductionAndPreview),
    ("Startup diagnostics survive unavailable directories and retain redacted nested exceptions and host errors",ServiceDiagnosticChecks.EarlyFailuresAndFallback),
    ("File diagnostics honor the service setting from startup",ServiceDiagnosticChecks.ConfigurableFileLogging),
    ("Startup diagnostics bound file size and prune old crash-loop sessions",ServiceDiagnosticChecks.RotationAndRetention),
    ("Manual preview samples have valid QR/EAN/Code128 payloads and reject invalid input",ManualCodePreviewChecks.SamplesAndValidation),
    ("Manual MXL codes decode exactly and leave article fields and production profile unchanged",ManualCodePreviewChecks.RenderAndDecode),
    ("Applicator indicators expose successful PC writes and expire stale protocol signals",ExchangeIndicatorChecks.SuccessfulWritesAndLostReplies),
    ("Applicator journals track confirmed alarm edges and cycle transitions in bounded memory",ApplicatorJournalChecks.ObservationAndRetention),
    ("QR L/M/Q/H protection is encoded in the final readable print raster at three printer DPIs",QrCorrectionChecks.FinalRasterLevels),
    ("Legacy QR protection stays M and invalid values are rejected",QrCorrectionChecks.LegacyAndInvalidValues),
    ("QR margins in modules fill their original area and persist through shared profiles without changing payloads",QrCorrectionChecks.ConfiguredQuietZones),
    ("MXL words with different glyph ink extents share the same row baseline",MxlTextLayoutChecks.SharedBaseline),
    ("MXL real-size pictures keep source density separate from printer DPI in preview and production",MxlNativePictureChecks.PhysicalSizeAndProduction),
    ("Intrinsic heavy regular faces and Arial width/weight aliases retain the requested family",FontDiscoveryChecks.IntrinsicWeightAndArialAliases),
    ("Source MXL preview keeps native physical dimensions for printing",MxlWideMergeChecks.SourcePreviewUsesPhysicalDimensions),
    ("MXL default and explicit picture frames preserve physical thickness and object boundaries",MxlPictureFrameChecks.DefaultAndExplicitFrames),
    ("MXL row/column-wide merges and axis-specific exceptions match explicit raster rectangles",MxlWideMergeChecks.RowsColumnsAndExceptions),
    ("Invalid MXL row/column-wide merge metadata is rejected",MxlWideMergeChecks.InvalidRanges),
    ("Missing MXL border attributes stay absent even with a solid first palette entry",MxlReferenceBorderChecks.AbsentBordersAreNotPaletteZero),
    ("MXL border thickness uses points rather than quarter-points at three print resolutions",MxlReferenceBorderChecks.ThicknessUsesPoints),
    ("Preview selection reads local or current ERP data without changing production or creating identifiers",ArticlePreviewChecks.ReadOnlySources),
    ("Filled MXL preview uses the chosen fields and identifies missing values without generating QR",ArticlePreviewChecks.FilledRaster),
    ("Manual print preview retains the archived QR when the catalogue batch differs",ArticlePreviewChecks.ManualPrintUsesFrozenBatch),
    ("Dotted MXL borders retain ink and gaps in preview and production at three print resolutions",MxlRegressionChecks.DottedBordersPreserveGaps),
    ("Installed fonts resolve by metadata independently of renamed files and share a conversion cache",FontDiscoveryChecks.RenamedFilesAndCache),
    ("TTC styles, DirectWrite width aliases and fresh font discovery preserve the original family",FontDiscoveryChecks.CollectionsAndMissingStyles),
    ("Native Windows per-user font registrations work without a refreshed system font manager",FontDiscoveryChecks.UserRegistryRegistration),
    ("Inactive snapshots and admin offline-entry prohibition cannot bypass selection",BatchPolicyChecks.InactiveSnapshotsAndOfflinePermission),
    ("An ambiguous active request cannot become an automatic disabled-marker skip",BatchPolicyChecks.UncertainRequestCannotBeSkipped),
    ("Both pallet sides finish the frozen old batch across a shift boundary",BatchPolicyChecks.PalletFinishesAcrossShiftBoundary),
    ("Shift identities honor 08:00/20:00 and overnight dates",BatchPolicyChecks.ShiftEdges),
    ("Current 1C batch requires a matching EKN and shift and is checked again before confirmation",BatchPolicyChecks.CurrentErpBatchMustMatchShift),
    ("Confirmed ERP rows remain frozen locally across restart and shift changes",BatchPolicyChecks.FrozenRowAndRestart),
    ("A restored batch starts print then apply when both line requests are already active",BatchPolicyChecks.StartWhenBothRequestsAsserted),
    ("Manual ERP and local batch selection works without a PLC request",BatchPolicyChecks.ManualSelectionWithoutLine),
    ("Only an active line request permits batch confirmation",BatchPolicyChecks.ConfirmationRequiresActiveLineRequest),
    ("Offline batch entry is blocked and stale shift confirmations are rejected",BatchPolicyChecks.OfflineAndStaleConfirmation),
    ("Disabled markers acknowledge durable skips without printing or pneumatic motion",BatchPolicyChecks.DisabledRequestCompletesWithoutHardware),
    ("Arial Narrow uses the original face or explains installation without substitution",MxlRegressionChecks.OriginalNarrowOrInstallationMessage),
    ("Network and S7 failures are distinct and ping never grants command permits",DeviceAvailabilityChecks.ClassificationAndPermits),
    ("Network observations expire across clock changes and share physical PLC areas",DeviceAvailabilityChecks.ExpiryAndAreas),
    ("Availability polling remains independent and bounds hung native calls",DeviceAvailabilityChecks.IndependentBoundedPolling),
    ("TCP fallback opens no S7 session and sends zero printer bytes",DeviceAvailabilityChecks.TcpFallbackIsReadOnly),
    ("An empty localized MXL string is accepted without hiding malformed records",MxlRegressionChecks.EmptyLocalizedCell),
    ("Thin MXL borders survive all following backgrounds",MxlRegressionChecks.SharedBordersSurviveFills),
    ("Logistics 48-digit segments, dates and truncated quantities",LogisticsCodeChecks.NumericAndDates),
    ("Invalid logistics sources, overflows and dates block generation",LogisticsCodeChecks.InvalidData),
    ("Logistics sources, independent captions and frozen retries",LogisticsCodeChecks.SourcesAndFreeze),
    ("Packaging MXL headers, rotated text, stale names and rotated Code128/EAN13 decode",PackagingMxlChecks.PreviewAndPrint),
    ("QR UTC epoch, ordered alphabet, online/offline modes and frozen retries",ArticleChecks.QrAlgorithm),
    ("Applicator cycles require an online Windows queue while standalone printing can still spool",DeviceAvailabilityChecks.WindowsDriverRequiresOnlineQueueForApplicatorCycles),
    ("Closing the last operator window blocks print dispatch until it is reopened",DeviceAvailabilityChecks.PrintingRequiresAnOpenOperatorInterface),
    ("An offline printer blocks applicator commands without dropping the PLC link",ApplicatorCycleChecks.OfflinePrinterInterlock),
    ("Printer settings save independently of article layouts and profiles",ApplicationConfigurationChecks.PrinterSettingsWithoutTemplate),
    ("Service restart requires an administrator and idle equipment",ApplicationConfigurationChecks.RestartServiceRequiresIdle),
    ("Settings restart waits for prepared jobs and blocks new work",ApplicationConfigurationChecks.DeferredRestartPreservesActiveJob),
    ("Print-only works without an applicator and publishes the fresh QR",ApplicatorCycleChecks.ManualPrintAndApply),
    ("A timed-out request permits a separate manual cycle",ApplicatorCycleChecks.ManualAfterLineTimeout),
    ("Reset explicitly retries the rejected roll at the apply position",ApplicatorCycleChecks.ResetAfterLineTimeout),
    ("Completion reconnects without another print and cannot be reused for a different roll",ApplicatorCycleChecks.WinderCompletionIdentity),
    ("SQL-issued winder cycles survive loss of the allocation response and held demand",ApplicatorCycleChecks.WinderPcAllocates),
    ("Remote SQL required fields and appended extras preserve quoting and reject overrides",ApplicationConfigurationChecks.SqlParameters),
    ("Full settings editor preserves typed presets, queues, profiles and binding edits",ApplicationConfigurationChecks.TypedEditor),
    ("A held winder request supplies a missing application sequence",PcStatusChecks.WinderApplySequence),
    ("PC status commits independently without replaying machine commands",PcStatusChecks.IndependentCommit),
    ("PC status failures abort and pallet DB areas remain isolated",PcStatusChecks.FailuresAndAreas),
    ("PC mode separates checkbox groups from automatic pause",PcStatusChecks.ModeProjection),
    ("Checkboxes independently control automatic admission and require explicit fault recovery",CheckboxControlChecks.IndependentAdmissionAndRecovery),
    ("The checkbox changes mode without bypassing production readiness",CheckboxControlChecks.ConfigurationAndEnableFailure),
    ("An idle reset is executed while marking is disabled and never prints",CheckboxControlChecks.ResetWithMarkingDisabled),
    ("PRN preview reconstructs exact raster pixels and rejects unknown commands",FilePreviewChecks.PrnRoundTrip),
    ("Opening an MXL file preserves source bytes and renders without printing",FilePreviewChecks.MxlReadOnly),
    ("Manual articles validate field limits and remain independent of ERP",ManualArticleChecks.ValidationAndSelection),
    ("Production defaults expose an empty catalog and allow offline device configuration",ProductionStartupChecks.DefaultsAndConfiguration),
    ("An unconfigured PLC factory stays disconnected and retries without stopping the host",ProductionStartupChecks.FactoryRetry),
    ("Application retries keep the original code and stop after two attempts",ApplicationRecoveryChecks.TwoAttempts),
    ("A printed label remains available whether the apply command failed or its response was lost",ApplicationRecoveryChecks.ApplyDelivery),
    ("An unconfirmed print can be applied manually to the original request",ApplicationRecoveryChecks.ManualAfterUnconfirmedPrint),
    ("A retry prepares a new copy and waits for the apply request",ApplicationRecoveryChecks.RetryBeforeApplyRequest),
    ("A held winder request gets a fresh cycle with the saved QR",ApplicationRecoveryChecks.RetryHeldWinderRequest),
    ("Standalone printing does not create an application recovery",ApplicationRecoveryChecks.StandalonePrintDoesNotPrompt),
    ("Application retry preparation requires PLC permission and confirmation and never repeats uncertain delivery",ApplicationRecoveryChecks.RetryPreparationFailures),
    ("Both pallet applicators use independent retry counters",ApplicationRecoveryChecks.PalletSides),
    ("One S7 connection keeps pallet DB areas isolated",S7Checks.SecondAreaIsolation),
    ("S7 stable revisions are checked before decoding torn strings",S7ProtocolChecks.RevisionsAndTornStrings),
    ("S7 status contract and final service outputs are verified",S7ProtocolChecks.StatusContractAndServiceOutputs),
    ("Winder allocation and reoffer commands require their supported contract versions",S7ProtocolChecks.WinderAllocationTransport),
    ("S7 settings guards and failed phases never commit",S7ProtocolChecks.SettingsGuardsAndFailures),
    ("S7 invalid commands, cancellation and revision wrap are guarded",S7ProtocolChecks.CommandGuardsCancellationAndRollover),
    ("S7 manual outputs require service mode and legacy protocols are rejected",S7ProtocolChecks.ManualGuardsAndConfiguration),
    ("Windows printer catalog comes from service identity and survives IPC without truncation",WindowsPrinterChecks.ServiceCatalogRoundTrip),
    ("A blocked spooler enumeration never holds the production command gate",WindowsPrinterChecks.EnumerationDoesNotBlockCommands),
    ("A failed printer list is read-only and never starts printing",WindowsPrinterChecks.CatalogFailureIsReadOnly),
    ("S7 native big endian layout and packed BOOLs match an independent vector",S7Checks.NativeWire),
    ("Pinned S7.Net+ reads, writes and bit commands work over a loopback S7 socket",S7WireChecks.RoundTrip),
    ("S7 malformed UDTs and WSTRING headers are rejected",S7Checks.MalformedNative),
    ("S7 connection reads only and commands preserve the v3 transaction",S7Checks.ReadOnlyAndCommands),
    ("S7 wrong DBs and failed writes never initialize or retry",S7Checks.WrongHeaderAndFailures),
    ("S7 blocked I/O explicitly aborts the transport",S7Checks.BlockedReadAborts),
    ("S7 manual writes preserve adjacent bits and reject status writes",S7Checks.ManualBitsAndWriteBoundary),
    ("S7 line commands and whole settings use the same versioned DB",S7Checks.LineCommandsAndSettings),
    ("Saved local SQL device addresses preserve S7 protocol and DB",S7Checks.SavedSettingsAndValidation),
    ("Read-only probe reports physical CPU mode without claiming an echo round trip",ConnectionProbeChecks.RunningWithoutWrites),
    ("Read-only probe does not invent CPU RUN for STOP, unknown mode or an inactive FB",ConnectionProbeChecks.StoppedOrStaleCannotPass),
    ("Connection probe aborts blocked I/O",ConnectionProbeChecks.BlockedReadIsAborted),
    ("Windows printer queues persist without requiring an IP or port",EquipmentSettingsChecks.WindowsPrinterQueue),
    ("Connection settings validate all devices, numeric IPs, ports and station identity",EquipmentSettingsChecks.Validation),
    ("Connection settings persist without hot-switching and apply on restart",EquipmentSettingsChecks.PersistenceAndRestart),
    ("Running, busy, prepared and automatic equipment cannot change addresses",EquipmentSettingsChecks.ActiveEquipmentGuards),
    ("A configuration write blocks all production admission",EquipmentSettingsChecks.InFlightWrite),
    ("A stale settings editor cannot overwrite a newer revision",EquipmentSettingsChecks.StaleEditor),
    ("An ambiguous settings commit requires a safe reload before production",EquipmentSettingsChecks.AmbiguousCommit),
    ("Absent local SQL and legacy schema never fake settings persistence",EquipmentSettingsChecks.ReadOnlyWithoutDatabase),
    ("Batch selection queries only the line code and confirms the displayed ERP row",BatchProductChecks.ExactSelection),
    ("Batch selection never falls back to local cache on ERP failure",BatchProductChecks.RemoteFailures),
    ("Explicit manual offline selection remains available during a batch change",BatchProductChecks.ManualOfflineSelection),
    ("A changing PLC request invalidates an in-flight ERP lookup",BatchProductChecks.ChangedDuringLookup),
    ("Stale, busy, expired and forged batch confirmations are rejected",BatchProductChecks.StaleConfirmation),
    ("A PLC change during the local SQL write cannot commit a batch",BatchProductChecks.ChangedDuringLocalWrite),
    ("ERP table identifiers and product code lengths are validated",BatchProductChecks.QueryValidation),
    ("Applicator nominal preparation/contact/return sequence",ApplicatorCycleChecks.Nominal),
    ("Applicator sensor faults and timeouts never confirm success",ApplicatorCycleChecks.Alarms),
    ("A line product mismatch asks for a batch change before printing",ApplicatorCycleChecks.ProductMismatch),
    ("An early winder apply request rejects if the current label never becomes ready",ApplicatorCycleChecks.EarlyApplyTimeout),
    ("An accepted disable finishes the current cycle and bypasses the next request",CheckboxControlChecks.DisableAfterAdmittedCycle),
    ("Prepared labels wait for a separate matching apply request",ApplicatorCycleChecks.SeparateApplyRequest),
    ("A changed line identity invalidates prepared labels",ApplicatorCycleChecks.ChangedUnit),
    ("Operator retry processes the current second-position roll after a mismatch",ApplicatorCycleChecks.ResetRecoversAtSecondPosition),
    ("Either pallet side can be bypassed while the other prints and applies",PalletPositionChecks.SelectiveBypass),
    ("Pallet positions prepare and apply independently",PalletPositionChecks.IndependentRequests),
    ("A failed pallet side never commands the other applicator",PalletPositionChecks.FailureIsolation),
    ("A stale apply request cannot move the applicator",ApplicatorCycleChecks.WrongApplySequence),
    ("Printing requires a positive PLC air-assist permit",ApplicatorCycleChecks.MissingPrintPermit),
    ("A missing label rejects the line request without another print",ApplicatorCycleChecks.MissingLabelRejectsLine),
    ("Marking switches block both pallet sides and protect pending prints",MarkingSwitches),
    ("Disabled automatic lines acknowledge skips and only new enabled requests print",AutomaticMarkingSwitches),
    ("IPC framing and size limits",Framing),
    ("Atomic request and job deduplication",Deduplication),
    ("Interrupted jobs require reconciliation",Recovery),
    ("One PLC failure does not block another",PlcIsolation),
    ("A single PLC serializes reads and writes",PlcSerialization),
    ("Transport success is not print confirmation",NoFalsePrintConfirmation),
    ("Uncertain print is not retried",NoDuplicatePrint),
    ("Both pallet sides run independently",PalletIndependence),
    ("Working link requires an exact fresh echo of the PC challenge",HeartbeatChecks.Startup),
    ("Good stale values cannot keep RUN alive",HeartbeatChecks.StaleGoodValues),
    ("Heartbeat rollover and wall-clock changes are safe",HeartbeatChecks.RolloverAndClock),
    ("Late responses require a new qualification",HeartbeatChecks.LateResponse),
    ("A restart invalidates old permits and pauses reception",HeartbeatChecks.Restart),
    ("Blocked I/O cannot keep cached PLC state usable",HeartbeatChecks.IndependentExpiry),
    ("A suspended virtual clock revokes cached permissions",HeartbeatChecks.SuspendedGuestClock),
    ("Queued commands are discarded on PLC restart",HeartbeatChecks.QueuedCommand),
    ("Applicator startup resets a retained fault only after a safe confirmed frame",HeartbeatChecks.ApplicatorStartupReset),
    ("Stopped and frozen PLC programs block writes",HeartbeatChecks.WorkerStopAndFreeze),
    ("An applicator restart invalidates an idle prepared label without application recovery",IdlePrintRestart),
    ("The anonymized MXL retains cells, merges and anchors",LabelChecks.SourceLayout),
    ("Windows driver prints a frozen PNG without PRN encoding",LabelChecks.WindowsDriverPng),
    ("Malformed and oversized MXL inputs are rejected",LabelChecks.InvalidInput),
    ("Printer language, dpi and required data are explicit",LabelChecks.RequiredData),
    ("QR and EAN decode from the final print raster",LabelChecks.BarcodeRoundTrip),
    ("Fingerprint RLL and ZSim recover the same raster",LabelChecks.PrinterRoundTrip),
    ("A rotated pallet layout fits the PM43 printhead",LabelChecks.Rotation),
    ("Missing data and invalid EAN stop before printing",LabelChecks.InvalidFields),
    ("Label fields remain canonical and old jobs stay compatible",LabelChecks.FieldSerialization),
    ("The service renders frozen fields and confines paths",LabelChecks.ServiceRenderer),
    ("Frozen PNG and PRN survive source changes and IPC",PreviewChecks.FreezeAndIpc),
    ("An archive failure stops before the printer",PreviewChecks.ArchiveFailureBlocksPrint),
    ("ERP selections refresh local articles and work offline",ArticleChecks.RefreshAndOffline)
};
int failed=0;
foreach(var(name,run)in cases) {
    try{await run();Console.WriteLine("PASS "+name);}
    catch(Exception ex){failed++;Console.WriteLine("FAIL "+name+": "+ex.Message);}
}
if(args.Contains("--database-integration")) {
    failed+=await DatabaseIntegrationChecks.RunAsync(Directory.GetCurrentDirectory());
    failed+=await CurrentErpPreviewSqlChecks.RunAsync();
}
return failed==0?0:1;

static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
static async Task Eventually(Func<bool> test,int ms=2500) {
    using var c=new CancellationTokenSource(ms);
    while(!test())await Task.Delay(20,c.Token);
}
static async Task ExpectFailure(Task t){try{await t;throw new Exception("Expected failure.");}catch(Exception ex)when(ex.Message!="Expected failure."){}}
static async Task MarkingSwitches() {
    await using var f=new Fixture();await f.Start();f.State.SetDatabase(true);f.State.SetUnit(f.Roll);f.State.SetUnit(f.Pallet);
    var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
    async Task<UiReply> Toggle(UnitKind kind,bool enabled)=>await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SetMarking,UnitKind:kind,Enabled:enabled),default);
    Check((await Toggle(UnitKind.Pallet,false)).Accepted,"Pallet disable rejected.");
    foreach(var id in new[]{MarkerId.PalletSide1,MarkerId.PalletSide2}) {
        Check(!f.Markers[id].TryQueue(MarkerAction.PrintAndApply,"disabled",f.Pallet,out _),"Disabled pallet side admitted direct work.");
        f.Plcs[id].ConfirmPrint=false;
        var sent=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Print,id),default);
        f.Plcs[id].ConfirmPrint=true;
        Check(sent.Accepted&&f.Printers[id].Calls==1&&f.Plcs[id].Applications==0&&f.Plcs[id].Preparations==0,
            "Manual print while bypassed did not send exactly one label without moving the applicator.");
        Check(f.Repository.Jobs.Single(job=>job.Marker==id).Stage==JobStage.Sent,"Unconfirmed manual output was marked printed.");
    }
    Check(f.Printers[MarkerId.Roll].Calls==0,"A pallet print was sent to the roll printer.");
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"roll-enabled",f.Roll,out var printed),"Pallet disable blocked rolls.");
    await printed.WaitAsync(TimeSpan.FromSeconds(3));
    Check((await Toggle(UnitKind.Roll,false)).Accepted,"Disable was rejected while a label was held.");
    Check(f.State.Snapshot().Marking is {RollEnabled:true,RollDisablePending:true,PalletEnabled:false},"Disable did not retain the held label.");
    await Eventually(()=>!f.State.AnyBusy);
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.ApplyLast,"finish-roll",null,out var applied),"Pending roll could not be completed.");
    await applied.WaitAsync(TimeSpan.FromSeconds(3));await Eventually(()=>!f.State.AnyBusy);
    Check((await Toggle(UnitKind.Roll,true)).Accepted,"Roll re-enable was rejected.");
    using(var held=f.State.TryBeginLine(UnitKind.Roll)) {
        Check(held is not null,"No line request was admitted.");
        Check((await Toggle(UnitKind.Roll,false)).Accepted&&f.State.Snapshot().Marking is {RollDisablePending:true},
            "Disable was not deferred for the admitted line request.");
        Check(!(await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SelectProduct,ProductCode:"100241"),default)).Accepted,"Product changed while a line request was admitted before marker queuing.");
    }
    Check((await Toggle(UnitKind.Roll,false)).Accepted,"Idle roll disable rejected.");
    Check((await Toggle(UnitKind.Pallet,true)).Accepted,"Pallet enable rejected.");
    Check(f.Markers[MarkerId.PalletSide1].TryQueue(MarkerAction.PrintAndApply,"enabled-again",f.Pallet,out var done),"Enabled pallet did not resume.");
    await done.WaitAsync(TimeSpan.FromSeconds(3));
    Check(f.Printers[MarkerId.Roll].Calls==1&&f.Plcs[MarkerId.Roll].Applications==1,"Roll switch caused duplicate work.");
    var failure=new RuntimeState(new(),saveMarking:_=>throw new IOException("Injected save failure"));
    failure.SetMarking(UnitKind.Roll,false);
    Check(!failure.MarkingEnabled(UnitKind.Roll),"A persistence failure prevented changing the live mode.");
    var restored=new RuntimeState(new(),marking:new(false,true));Check(!restored.MarkingEnabled(UnitKind.Roll)&&restored.MarkingEnabled(UnitKind.Pallet),"Saved modes did not restore independently.");
}
static async Task AutomaticMarkingSwitches() {
    await using var f=new Fixture(includeLines:true);await f.Start();f.State.SetDatabase(true);
    f.LinePlcs[UnitKind.Roll].ApplyRequest=true;f.LinePlcs[UnitKind.Pallet].ApplyRequest=true;f.LinePlcs[UnitKind.Pallet].Second!.Request=true;f.LinePlcs[UnitKind.Pallet].Second!.ApplyRequest=true;f.LinePlcs[UnitKind.Pallet].Second!.ApplySequence=11;
    f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
    await Eventually(()=>f.LinePlcs[UnitKind.Roll].Completions==1&&f.LinePlcs[UnitKind.Pallet].Completions>0,4000);
    Check(f.Repository.Jobs.Length==1&&f.Repository.Jobs.Single().Marker==MarkerId.Roll,"Disabled pallet created automatic print jobs.");
    Check(f.LinePlcs[UnitKind.Pallet].Completions>0&&f.LinePlcs[UnitKind.Pallet].Rejections==0,"Disabled pallet was not acknowledged as an intentional skip.");
    await Eventually(()=>f.State.Snapshot().Marking is {RollCanChange:true,PalletCanChange:true}&&f.LinePlcs[UnitKind.Pallet].Second!.Completions>0);
    f.State.SetMarking(UnitKind.Roll,false);f.LinePlcs[UnitKind.Roll].OfferedSequence=f.LinePlcs[UnitKind.Roll].ApplySequence=2;
    f.LinePlcs[UnitKind.Roll].Request=true;f.State.SetMarking(UnitKind.Pallet,true);f.State.SetRunning(true);
    // The old pallet was deliberately skipped. Enabling marking must never print it.
    var pallet=f.LinePlcs[UnitKind.Pallet];pallet.OfferedSequence=2;pallet.UnitNumber=1285;pallet.ApplySequence=2;pallet.Request=true;
    pallet.Second!.OfferedSequence=12;pallet.Second.UnitNumber=1285;pallet.Second.ApplySequence=12;pallet.Second.Request=true;
    await Eventually(()=>pallet.Completions==2&&pallet.Second.Completions==2&&f.LinePlcs[UnitKind.Roll].Completions==2,4000);
    Check(f.Repository.Jobs.Length==3&&f.Repository.Jobs.All(j=>j.Stage==JobStage.Applied),"Re-enabled pallet did not complete both sides exactly once.");
    Check(f.Printers.Values.All(p=>p.Calls==1)&&f.LinePlcs[UnitKind.Roll].Completions==2&&f.LinePlcs[UnitKind.Roll].Rejections==0,"Switching duplicated output or lost a disabled roll bypass.");
}
static async Task Framing() {
    using var data=new MemoryStream();
    var r=new UiRequest(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll);
    await PipeWire.WriteAsync(data,r,default);data.Position=0;
    Check(await PipeWire.ReadAsync<UiRequest>(data,default)==r,"Round trip mismatch.");
    using var invalid=new MemoryStream();byte[] prefix=new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(prefix,PipeWire.MaximumFrame+1);invalid.Write(prefix);invalid.Position=0;
    await ExpectFailure(PipeWire.ReadAsync<UiRequest>(invalid,default));
}
static async Task Deduplication() {
    var repo=new SimulationRepository();
    var accept=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.AcceptRequestAsync("same",default)));
    Check(accept.All(r=>r.Stage==RequestStage.Queued),"Unexpected request state.");
    var starts=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.TryStartRequestAsync("same",default)));
    Check(starts.Count(x=>x)==1,"Request was started twice.");
    var unit=await repo.GetUnitAsync(UnitKind.Roll,"034827",default);
    var jobs=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.GetOrCreateJobAsync("same",MarkerId.Roll,unit,default)));
    Check(jobs.Select(j=>j.Id).Distinct().Count()==1,"Duplicate print job.");
    var changed=unit with{LengthMetres=100};
    Check((await repo.GetOrCreateJobAsync("same",MarkerId.Roll,changed,default)).Unit.LengthMetres==850,"Frozen job data changed.");
}
static async Task Recovery() {
    var repo=new SimulationRepository();var u=await repo.GetUnitAsync(UnitKind.Roll,"034827",default);
    foreach(var stage in new[]{JobStage.Sending,JobStage.Sent,JobStage.Printed,JobStage.Applied}) {
        var job=await repo.GetOrCreateJobAsync(stage.ToString(),MarkerId.Roll,u,default);
        await repo.SetJobStageAsync(job.Id,stage,null,default);
    }
    await repo.AcceptRequestAsync("active",default);await repo.TryStartRequestAsync("active",default);
    await repo.RecoverAsync(default);
    Check(repo.Jobs.Count(j=>j.Stage==JobStage.Uncertain)==3,"Interrupted jobs were not blocked.");
    Check(repo.Jobs.Count(j=>j.Stage==JobStage.Applied)==1,"Confirmed applied job was changed.");
    Check((await repo.AcceptRequestAsync("active",default)).Stage==RequestStage.Uncertain,"Request restarted automatically.");
}
static async Task PlcIsolation() {
    var a=new PlcOptions{Id="bad",Role=PlcRole.RollLine,PollMs=50,IoTimeoutMs=200};
    var b=new PlcOptions{Id="good",Role=PlcRole.PalletLine,PollMs=50,IoTimeoutMs=200};
    var settings=new EquipmentOptions{Plcs=[a,b]};var state=new RuntimeState(settings);
    var bad=new FakePlc{FailReads=true};var good=new FakePlc();
    using var wa=new PlcWorker(a,()=>bad,state);using var wb=new PlcWorker(b,()=>good,state);
    await wa.StartAsync(default);await wb.StartAsync(default);
    try{await Eventually(()=>good.Reads>=6);Check(state.Frame("good") is not null,"Healthy PLC blocked.");Check(state.Frame("bad") is null,"Failed PLC marked connected.");}
    finally{await wa.StopAsync(default);await wb.StopAsync(default);}
}
static async Task PlcSerialization() {
    var p=new PlcOptions{Id="one",Role=PlcRole.RollLine,PollMs=50,IoTimeoutMs=500};
    var state=new RuntimeState(new(){Plcs=[p]});var fake=new FakePlc();
    using var worker=new PlcWorker(p,()=>fake,state);await worker.StartAsync(default);
    try {
        await Eventually(()=>state.Frame("one") is not null);
        await Task.WhenAll(Enumerable.Range(1,15).Select(i=>worker.WriteAsync(new(PlcCommandCode.Reset,(uint)i),default)));
        Check(fake.MaximumConcurrent==1,"Concurrent operations used the same PLC connection.");
    } finally{await worker.StopAsync(default);}
}
static async Task NoFalsePrintConfirmation() {
    await using var f=new Fixture();f.Plcs[MarkerId.Roll].ConfirmPrint=false;
    await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"no-ack",f.Roll,out var done),"Queue rejected.");
    await ExpectFailure(done.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"Network send counted as printed.");
    Check(f.Plcs[MarkerId.Roll].Applications==0,"Application was triggered without print confirmation.");
}
static async Task NoDuplicatePrint() {
    await using var f=new Fixture();f.Printers[MarkerId.Roll].Fail=true;await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"ambiguous",f.Roll,out var first),"Queue rejected.");
    await ExpectFailure(first.WaitAsync(TimeSpan.FromSeconds(3)));
    await Eventually(()=>!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Busy);
    f.Plcs[MarkerId.Roll].ClearLabel();await Task.Delay(80);
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"ambiguous",f.Roll,out var second),"Queue rejected.");
    await ExpectFailure(second.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Printers[MarkerId.Roll].Calls==1,"Ambiguous print retransmitted.");
    Check(f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"Ambiguous job was not retained.");
}
static async Task PalletIndependence() {
    await using var f=new Fixture();f.Printers[MarkerId.PalletSide2].Fail=true;await f.Start();
    Check(f.Markers[MarkerId.PalletSide1].TryQueue(MarkerAction.PrintAndApply,"pallet",f.Pallet,out var first),"Side 1 rejected.");
    Check(f.Markers[MarkerId.PalletSide2].TryQueue(MarkerAction.PrintAndApply,"pallet",f.Pallet,out var second),"Side 2 rejected.");
    await first.WaitAsync(TimeSpan.FromSeconds(3));await ExpectFailure(second.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Repository.Jobs.Single(j=>j.Marker==MarkerId.PalletSide1).Stage==JobStage.Applied,"Healthy pallet side blocked.");
    Check(f.Repository.Jobs.Single(j=>j.Marker==MarkerId.PalletSide2).Stage==JobStage.Uncertain,"Side 2 failure lost.");
}
static async Task IdlePrintRestart() {
    await using var f=new Fixture();await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"idle-print",f.Roll,out var done),"Print was rejected.");
    await done.WaitAsync(TimeSpan.FromSeconds(3));
    Check(f.Repository.Jobs.Single().Stage==JobStage.Printed,"Print was not confirmed.");
    f.Plcs[MarkerId.Roll].Epoch=2;
    await Eventually(()=>f.Repository.Jobs.Single().Stage==JobStage.Failed);
    await Eventually(()=>f.State.Snapshot().Plcs.Single(p=>p.Id==MarkerId.Roll.ToString()).CanCommand);
    Check(!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply,"A stale printed job was offered for application.");
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.ApplyLast,"old-apply",null,out var apply),"Apply request was not queued for validation.");
    await ExpectFailure(apply.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Plcs[MarkerId.Roll].Applications==0&&f.Printers[MarkerId.Roll].Calls==1,"Restart caused application or reprinting.");
}

sealed class CountingPrinter : IPrinterTransport {
    public int Calls;public bool Fail;public Action? Completed;
    public Task SendAsync(byte[] b,Guid id,CancellationToken ct){ct.ThrowIfCancellationRequested();Interlocked.Increment(ref Calls);if(Fail)throw new IOException("Injected lost acknowledgement.");Completed?.Invoke();return Task.CompletedTask;}
}
sealed class FakePlc : IPlcTransport {
    public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct){ct.ThrowIfCancellationRequested();if(status.Area==1&&Second is not null)return Second.PublishPcStatusAsync(status with{Area=0},ct);_heartbeat=status.Heartbeat;return Task.CompletedTask;}
    private int _active;
    public int MaximumConcurrent,Reads,Applications,Completions,CompletionWrites,Rejections,Preparations,Announcements;
    public uint OfferedSequence,UnitNumber,ApplySequence=1;public bool Request,ApplyRequest,Ready=true;
    public uint ContractVersion=4,WinderSession,WinderOffer;
    public bool WinderOfferActive;
    public uint LastCycleAssignment;
    public Action? OnWinderReoffer;
    public string ProductCode="100241";
    public bool IssuePrintPermit=true;
    public int NoLabelFailures,ApplyFailures;
    public bool FailBeforeApplyCommit,LoseApplyAcknowledgement,HoldLineRequests;
    public Action<PlcCommandCode>? OnBeforeCommit;
    public FakePlc? Second;
    private readonly HashSet<(uint Epoch,uint Request)> _completedRequests=[];
    private uint _announced;
    private bool _fault;
    private ApplicatorFault _faultCode;
    public void CompletePrint(){
        if(!ConfirmPrint)return;
        if(NoLabelFailures>0){NoLabelFailures--;_fault=true;_faultCode=ApplicatorFault.NoLabelAfterPrint;return;}
        _printed=_announced;_label=true;
    }
    public bool FailReads,ConfirmPrint=true;
    private uint _printed,_applied,_heartbeat;private bool _label;
    public uint Epoch=1;
    public Task ConnectAsync(CancellationToken ct)=>Task.CompletedTask;
    private async Task Operation(CancellationToken ct) {
        int active=Interlocked.Increment(ref _active);MaximumConcurrent=Math.Max(MaximumConcurrent,active);
        try{await Task.Delay(5,ct);}finally{Interlocked.Decrement(ref _active);}
    }
    public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
        await Operation(ct);Interlocked.Increment(ref Reads);if(FailReads)throw new IOException("Injected disconnect.");
        return new(OfferedSequence,Request,Ready,_label,_fault,UnitNumber,_printed,_applied,true,_heartbeat,Epoch,
            ProductCode:ProductCode,ApplyRequest:ApplyRequest,ApplyRequestSequence:ApplySequence,
            PrintPermitSequence:IssuePrintPermit?_announced:0,Cycle:_fault?ApplicatorStep.Fault:_label?ApplicatorStep.AwaitingApply:_announced!=0&&_announced!=_applied?ApplicatorStep.Printing:ApplicatorStep.Idle,
            FaultCode:_faultCode,LabelPresent:_label,ContractVersion:ContractVersion) {
            WinderSession=WinderSession,WinderOffer=WinderOffer,WinderOfferActive=WinderOfferActive
        };
    }
    public Task<PlcFrame> ReadAreaAsync(byte area,CancellationToken ct)=>area==0?ReadAsync(ct):Second is not null?Second.ReadAsync(ct):throw new ArgumentException("No second area.");
    public Task WriteAsync(PlcCommand c,CancellationToken ct)=>WriteAsync(c,null,ct);
    public async Task WriteAsync(PlcCommand c,Action? beforeCommit,CancellationToken ct) {
        if(c.Area==1&&Second is not null){await Second.WriteAsync(c with{Area=0},beforeCommit,ct);return;}
        await Operation(ct);
        if(c.ExpectedRunEpoch!=Epoch)throw new IOException("Injected epoch mismatch.");
        if(c.Code==PlcCommandCode.Apply&&FailBeforeApplyCommit)throw new IOException("Injected apply write failure before commit.");
        ct.ThrowIfCancellationRequested();
        OnBeforeCommit?.Invoke(c.Code);
        beforeCommit?.Invoke();
        if(c.Code==PlcCommandCode.AssignWinderCycle) {
            if(c.RequestSequence==0&&WinderSession==0)WinderSession=c.JobSequence;
            else if(WinderOfferActive&&WinderOffer==c.RequestSequence&&OfferedSequence==0)
                OfferedSequence=ApplySequence=LastCycleAssignment=c.JobSequence;
            return;
        }
        if(c.Code==PlcCommandCode.ReofferWinderCycle) {
            if(ContractVersion==6&&Request&&ApplyRequest&&WinderOfferActive&&WinderOffer==c.RequestSequence&&
               OfferedSequence==c.JobSequence&&!_completedRequests.Contains((Epoch,c.JobSequence))) {
                WinderOffer++;
                OfferedSequence=ApplySequence=0;
                OnWinderReoffer?.Invoke();
            }
            return;
        }
        if(c.Code==PlcCommandCode.AnnouncePrint){Interlocked.Increment(ref Announcements);_announced=c.JobSequence;}
        if(c.Code==PlcCommandCode.Apply){Interlocked.Increment(ref Applications);if(ApplyFailures>0){ApplyFailures--;_fault=true;_faultCode=ApplicatorFault.LabelLost;}else _applied=c.JobSequence;_label=false;}
        if(c.Code==PlcCommandCode.Apply&&LoseApplyAcknowledgement)throw new IOException("Injected missing apply commit response.");
        if(c.Code==PlcCommandCode.Reset){_label=false;_announced=0;_fault=false;_faultCode=ApplicatorFault.None;}
        if(c.Code==PlcCommandCode.Prepared)Interlocked.Increment(ref Preparations);
        // The line exchange FB accepts terminal results only for the current request and
        // never turns a repeated acknowledgement into another completed item.
        if(c.Code==PlcCommandCode.Complete&&(c.RequestSequence==OfferedSequence||ApplyRequest&&c.RequestSequence==ApplySequence)) {
            Interlocked.Increment(ref CompletionWrites);
            if(!HoldLineRequests) {
                if(!Request&&c.RequestSequence==ApplySequence)ApplyRequest=false;
                Request=false;
            }
            if(_completedRequests.Add((Epoch,c.RequestSequence)))Interlocked.Increment(ref Completions);
        }
        if(c.Code==PlcCommandCode.Reject){Interlocked.Increment(ref Rejections);Request=false;}
    }
    public void ClearLabel(){_label=false;_announced=0;}
    public void Abort(){}
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}
sealed class Fixture : IAsyncDisposable {
    public readonly SimulationRepository Repository=new();
    public readonly Dictionary<MarkerId,FakePlc> Plcs=[];
    public readonly Dictionary<MarkerId,CountingPrinter> Printers=[];
    public readonly Dictionary<MarkerId,MarkerWorker> Markers=[];
    public readonly RuntimeState State;
    public readonly EquipmentOptions Settings;
    public readonly Dictionary<UnitKind,FakePlc> LinePlcs=[];
    public readonly UnitData Roll=new(UnitKind.Roll,"034827",new("100241","Материал","261010-01",new(2026,10,10)),850,0);
    public readonly UnitData Pallet=new(UnitKind.Pallet,"001284",new("100241","Материал","261010-01",new(2026,10,10)),0,24);
    private readonly List<Microsoft.Extensions.Hosting.BackgroundService> _workers=[];
    public Fixture(Func<RuntimeState,IPrintRenderer>? renderFactory=null,bool includeLines=false,bool recoveries=false,Func<IProductionRepository,RuntimeState,EquipmentOptions,IProductionRepository>? repositoryFactory=null,TimeProvider? clock=null,Action<MarkingMode>? saveMarking=null) {
        var o=new EquipmentOptions{Simulation=true,InitialProductCode="100241",PrintedTimeoutMs=250,ApplyTimeoutMs=500,PrepareAckTimeoutMs=200};Settings=o;
        foreach(var id in Enum.GetValues<MarkerId>()) {
            o.Plcs.Add(new(){Id=id.ToString(),Role=id==MarkerId.Roll?PlcRole.RollApplicator:id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator,PollMs=50,IoTimeoutMs=500});
            o.Markers.Add(new(){Id=id,ApplicatorPlcId=id.ToString()});Plcs[id]=new();Printers[id]=new(){Completed=Plcs[id].CompletePrint};
        }
        if(includeLines)foreach(var kind in Enum.GetValues<UnitKind>()) {
            o.Plcs.Add(new(){Id=kind+"Line",Role=kind==UnitKind.Roll?PlcRole.RollLine:PlcRole.PalletLine,S7=new(){PalletSide2DbNumber=kind==UnitKind.Pallet?101:null},PollMs=50,IoTimeoutMs=500});
            LinePlcs[kind]=new(){Request=true,OfferedSequence=1,UnitNumber=kind==UnitKind.Roll?34827u:1284u};
        }
        if(includeLines)LinePlcs[UnitKind.Pallet].Second=new(){OfferedSequence=11,UnitNumber=1284u};
        State=new(o,clock,saveMarking:saveMarking);var production=repositoryFactory?.Invoke(Repository,State,o)??Repository;
        var connections=o.Plcs.Select(p=>new PlcWorker(p,()=>p.Role is PlcRole.RollLine or PlcRole.PalletLine?LinePlcs[p.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet]:Plcs[Enum.Parse<MarkerId>(p.Id)],State)).ToArray();
        _workers.AddRange(connections);var bus=new PlcBus(connections,State);
        foreach(var m in o.Markers) {
            var print=new PrintWorker(m,Printers[m.Id],production);_workers.Add(print);
            var marker=new MarkerWorker(m,o,State,production,renderFactory?.Invoke(State)??new SimulationRenderer(),print,bus,recoveries?Repository:null);_workers.Add(marker);Markers[m.Id]=marker;
        }
        if(includeLines)_workers.AddRange(PlcAreas.Expand(o.Plcs).Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line).Select(p=>new LineWorker(p,o,State,production,Markers.Values,bus)));
    }
    public async Task Start(){foreach(var w in _workers)await w.StartAsync(default);await WaitReady();}
    private async Task WaitReady(){using var ct=new CancellationTokenSource(2500);while(State.Snapshot().Plcs.Any(p=>!p.CanCommand))await Task.Delay(20,ct.Token);}
    public async ValueTask DisposeAsync(){foreach(var w in _workers.AsEnumerable().Reverse()){await w.StopAsync(default);w.Dispose();}}
}





