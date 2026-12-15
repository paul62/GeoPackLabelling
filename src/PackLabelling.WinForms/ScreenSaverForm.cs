using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed partial class ScreenSaverForm : Form
{
    private static readonly Color InactiveText = Color.FromArgb(179, 192, 208);
    private static readonly Color UnknownText = Color.FromArgb(133, 152, 175);
    private static readonly Color InactiveBackground = Color.FromArgb(29, 43, 62);
    private static readonly Color UnknownBackground = Color.FromArgb(23, 34, 50);
    private static readonly Color RequestBackground = Color.FromArgb(20, 86, 62);
    private static readonly Color AlarmBackground = Color.FromArgb(164, 32, 46);

    private readonly EquipmentClient? _client;
    private readonly PreviewSlot _roll;
    private readonly PreviewSlot _pallet;
    private CancellationTokenSource? _stop;

    public ScreenSaverForm()
    {
        InitializeComponent();
        _roll = new PreviewSlot(rollPreview);
        _pallet = new PreviewSlot(palletPreview);
        rollPreview.AutoRotateToFit = true;
        palletPreview.AutoRotateToFit = true;
    }

    internal ScreenSaverForm(string pipeName, bool formTest) : this()
    {
        _client = new EquipmentClient(pipeName, formTest, readOnly: true);
        _client.ConnectionChanged += online => { if (!online) ShowDisconnected(); };
        _client.SnapshotReceived += ShowSnapshot;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_client is null || IsDisposed) return;

        using var stop = new CancellationTokenSource();
        _stop = stop;
        ShowDisconnected();
        try { await _client.PollAsync(stop.Token); }
        finally { _stop = null; }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _stop?.Cancel();
        _client?.Dispose();
        base.OnFormClosed(e);
    }

    private void ShowDisconnected()
    {
        if (IsDisposed || _stop?.IsCancellationRequested != false) return;
        ShowSnapshot(null);
        ClearPreview(_roll, "");
        ClearPreview(_pallet, "");
    }

    private void ShowSnapshot(UiSnapshot? snapshot)
    {
        if (IsDisposed || _stop?.IsCancellationRequested != false) return;

        ekn.Text = "EKN  " + (string.IsNullOrWhiteSpace(snapshot?.Product.Code) ? "—" : snapshot.Product.Code);
        product.Text = snapshot is null ? "НЕТ СВЯЗИ СО СЛУЖБОЙ" : snapshot.Product.Name;
        product.ForeColor = snapshot is null ? Color.FromArgb(255, 166, 173) : InactiveText;

        var plcs = snapshot?.Plcs ?? [];
        var rollLine = plcs.Where(plc => plc.Role == PlcRole.RollLine).ToArray();
        var palletLine = plcs.Where(plc => plc.Role is PlcRole.PalletLine or PlcRole.PalletSide2Line).ToArray();
        SetRequests(rollLine, rollPrepare, rollApply);
        SetRequests(palletLine, palletPrepare, palletApply);

        SetIndicator(rollLineAlarm, "НАМОТЧИК", LineAlarm(rollLine), alarm: true);
        SetIndicator(palletLineAlarm, "ПАЛЛЕТАЙЗЕР", LineAlarm(palletLine), alarm: true);
        SetApplicatorAlarm(rollAlarm, "АППЛ. РУЛОНА", snapshot, MarkerId.Roll, PlcRole.RollApplicator);
        SetApplicatorAlarm(pallet1Alarm, "АППЛ. ПОДДОНА 1", snapshot, MarkerId.PalletSide1, PlcRole.PalletSide1Applicator);
        SetApplicatorAlarm(pallet2Alarm, "АППЛ. ПОДДОНА 2", snapshot, MarkerId.PalletSide2, PlcRole.PalletSide2Applicator);

        if (snapshot is null) return;
        ShowPreview(_roll, snapshot, MarkerId.Roll, snapshot.CurrentPrintPreview(UnitKind.Roll));
        var palletLabel = snapshot.CurrentPrintPreview(UnitKind.Pallet);
        var palletMarker = palletLabel?.Marker
            ?? snapshot.Markers.FirstOrDefault(marker => marker.Id != MarkerId.Roll && marker.UseManualTemplate)?.Id
            ?? (snapshot.Marking?.IsEnabled(MarkerId.PalletSide1) == false ? MarkerId.PalletSide2 : MarkerId.PalletSide1);
        ShowPreview(_pallet, snapshot, palletMarker, palletLabel);
    }

    private static void SetRequests(PlcView[] line, Label prepare, Label apply)
    {
        SetIndicator(prepare, "ПОДГОТОВКА", Signal(line, "Запрос"));
        SetIndicator(apply, "НАКЛЕИВАНИЕ", Signal(line, "Запрос нанесения"));
    }

    private static bool? Signal(IEnumerable<PlcView> plcs, string name) =>
        Combine(plcs.Where(plc => plc.CanCommand)
            .Select(plc => plc.Exchange?.Signals.FirstOrDefault(signal => signal.Name == name)?.Active));

    private static bool? CpuAlarm(IEnumerable<PlcView> plcs) =>
        Combine(plcs.Where(plc => plc.Connected).Select(plc => plc.Exchange?.CpuErrorActive));

    private static bool? LineAlarm(PlcView[] plcs) => Combine([Signal(plcs, "Авария"), CpuAlarm(plcs)]);

    private static void SetApplicatorAlarm(Label indicator, string title, UiSnapshot? snapshot, MarkerId marker, PlcRole role)
    {
        var status = snapshot?.ApplicatorAlarms?.FirstOrDefault(alarm => alarm.Marker == marker);
        var plcs = snapshot?.Plcs.Where(plc => plc.Role == role) ?? [];
        bool? applicatorAlarm = status is { Known: true } ? status.Code.HasValue : Signal(plcs, "Авария");
        bool? recoveryPending = snapshot?.RollRecoveries?.Any(recovery => recovery.Marker == marker) == true ? true : null;
        SetIndicator(indicator, title, Combine([applicatorAlarm, CpuAlarm(plcs), recoveryPending]), alarm: true);
    }

    private static bool? Combine(IEnumerable<bool?> states)
    {
        bool? combined = null;
        foreach (bool? state in states)
        {
            if (state == true) return true;
            if (state == false) combined = false;
        }
        return combined;
    }

    private static void SetIndicator(Label indicator, string title, bool? active, bool alarm = false)
    {
        indicator.Text = (active == true ? "●  " : "○  ") + title;
        indicator.ForeColor = active switch { true => Color.White, false => InactiveText, _ => UnknownText };
        indicator.BackColor = active switch
        {
            true => alarm ? AlarmBackground : RequestBackground,
            false => InactiveBackground,
            _ => UnknownBackground
        };
        indicator.AccessibleDescription = active switch
        {
            true => alarm ? "Авария" : "Активен",
            false => alarm ? "Аварий нет" : "Неактивен",
            _ => "Нет данных"
        };
    }

    private void ShowPreview(PreviewSlot slot, UiSnapshot snapshot, MarkerId marker, LabelPreviewInfo? label)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Product.Code))
        {
            ClearPreview(slot, "Нет макета");
            return;
        }

        var target = label is null
            ? new PreviewTarget(marker, null, snapshot.Product.Code, snapshot.Product, snapshot.Article?.CachedUtc,
                snapshot.Markers.FirstOrDefault(m => m.Id == marker && m.UseManualTemplate)?.ManualTemplateFile)
            : new PreviewTarget(marker, label.JobId, label.ProductCode);
        if (target != slot.Target)
        {
            ClearPreview(slot, label is null ? "Загрузка макета…" : "Загрузка этикетки…");
            slot.Target = target;
        }

        if (slot.Load is null && DateTimeOffset.UtcNow >= slot.RetryAfter && _stop is { } stop)
            _ = LoadPreviewAsync(slot, slot.Target!, stop.Token);
    }

    private static void ClearPreview(PreviewSlot slot, string message)
    {
        slot.Load?.Cancel();
        slot.Load = null;
        slot.Target = null;
        slot.RetryAfter = DateTimeOffset.MinValue;
        slot.Control.ShowPreview(null, message);
    }

    private async Task LoadPreviewAsync(PreviewSlot slot, PreviewTarget target, CancellationToken stop)
    {
        using var load = CancellationTokenSource.CreateLinkedTokenSource(stop);
        slot.Load = load;
        LabelPreviewImage? image = null;
        try
        {
            image = await _client!.ReadScreenSaverPreviewAsync(target.Marker, target.ProductCode, target.JobId, load.Token);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { }
        finally
        {
            if (slot.Load == load) slot.Load = null;
        }
        if (IsDisposed || load.IsCancellationRequested || !ReferenceEquals(slot.Target, target)) return;
        slot.RetryAfter = image is null ? DateTimeOffset.UtcNow.AddSeconds(10) : DateTimeOffset.MaxValue;
        slot.Control.ShowPreview(image, target.JobId is null ? "Нет макета" : "Этикетка недоступна");
    }

    private sealed record PreviewTarget(MarkerId Marker, Guid? JobId, string ProductCode,
        ProductData? Product = null, DateTimeOffset? ArticleRevision = null, string? ManualFile = null);

    private sealed class PreviewSlot(LabelPreview control)
    {
        public LabelPreview Control { get; } = control;
        public PreviewTarget? Target { get; set; }
        public CancellationTokenSource? Load { get; set; }
        public DateTimeOffset RetryAfter { get; set; } = DateTimeOffset.MinValue;
    }
}
