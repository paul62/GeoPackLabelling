using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed partial class PreviewCodeEditor : Form {
    private readonly ResponsiveLayout _responsiveLayout = new();
    private sealed record CodeRow(PreviewCode Target, Label Name, TextBox Value);
    private readonly Dictionary<string,CheckBox> _types = new(StringComparer.Ordinal);
    private readonly List<CodeRow> _entries = [];
    private readonly string? _qrPrefix;
    internal PreviewCode[]? Applied { get; private set; }

    public PreviewCodeEditor() => InitializeComponent();

    internal PreviewCodeEditor(PreviewCode[] codes, ArticlePreviewData? data = null, IReadOnlyList<PreviewCode>? edited = null) : this() {
        if (data?.Fields.GetValueOrDefault("QRSiteAddress") is { Length: > 0 } site &&
            data.Fields.GetValueOrDefault("QRManufacturer") is { Length: > 0 } manufacturer)
            _qrPrefix = site + manufacturer;

        foreach (var (type, check) in new[]{("Qr",_qr),("Ean13",_ean),("Code128",_code128)}) {
            check.Enabled = codes.Any(code => code.Symbology == type);
            check.Checked = check.Enabled && edited?.Any(code => code.Symbology == type &&
                codes.Any(target => target.Name == code.Name && target.Symbology == type)) == true;
            _types.Add(type,check);
            check.CheckedChanged += (_,_) => UpdateSelection();
        }

        foreach (var target in codes.Where(code => _types.ContainsKey(code.Symbology))) {
            var previous = edited?.FirstOrDefault(code => code.Name == target.Name && code.Symbology == target.Symbology);
            var name = Theme.Label(_types[target.Symbology].Text + " · " + target.Name,17);
            var value = new TextBox { Font = Theme.Font(17), MaxLength = 128, Text = previous?.Value ?? "" };
            value.AccessibleName = name.Text;
            _entries.Add(new(target,name,value));
            _rows.Controls.AddRange([name,value]);
        }

        _clear.Click += (_,_) => ClearCodes();
        _generate.Click += (_,_) => Generate();
        _apply.Click += (_,_) => Apply();
        _cancel.Click += (_,_) => Close();
        _rows.ClientSizeChanged += (_,_) => PerformLayout();
        UpdateSelection();
        _responsiveLayout.Start(
            (_qr, new Rectangle(12, 8, 292, 36)),
            (_ean, new Rectangle(304, 8, 292, 36)),
            (_code128, new Rectangle(596, 8, 292, 36)),
            (_generate, new Rectangle(12, 52, 876, 46)),
            (_rows, new Rectangle(12, 106, 876, 426)),
            (_status, new Rectangle(12, 540, 876, 32)),
            (_clear, new Rectangle(12, 581, 286, 54)),
            (_apply, new Rectangle(306, 581, 286, 54)),
            (_cancel, new Rectangle(600, 581, 286, 54)));
        PerformLayout();
    }

    private void UpdateSelection() {
        foreach (var row in _entries) row.Value.Enabled = _types[row.Target.Symbology].Checked;
        _generate.Enabled = _types.Values.Any(check => check.Enabled && check.Checked);
    }

    private void ClearCodes() {
        foreach (var check in _types.Values) check.Checked = false;
        foreach (var row in _entries) row.Value.Clear();
        _status.Text = "";
    }

    private void Generate() {
        try {
            // Multiple areas may use the same profile field and therefore need the same sample.
            var values = _types.Where(pair => pair.Value.Enabled && pair.Value.Checked).ToDictionary(
                pair => pair.Key, pair => MxlCodePreview.Generate(pair.Key,_qrPrefix),StringComparer.Ordinal);
            foreach (var row in _entries)
                if (values.TryGetValue(row.Target.Symbology,out string? value)) row.Value.Text = value;
            _status.Text = "";
        } catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void Apply() {
        try {
            var result = _entries.Where(row => row.Value.Enabled && row.Value.Text.Length > 0)
                .Select(row => row.Target with { Value = row.Value.Text }).ToArray();
            foreach (var code in result) MxlCodePreview.Validate(code);
            Applied = result;
            _status.Text = "";
        } catch (Exception ex) { _status.Text = ex.Message; }
    }

    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);
        if (!_responsiveLayout.IsReady) return;
        int w = ClientSize.Width, h = ClientSize.Height;
        int x = 12, choiceWidth = (w - 24) / 3;
        foreach (var check in _types.Values) {
            _responsiveLayout.SetBounds(check, x,8,choiceWidth,36);
            x += choiceWidth;
        }
        _responsiveLayout.SetBounds(_generate, 12,52,w-24,46);
        _responsiveLayout.SetBounds(_rows, 12,106,w-24,Math.Max(1,h-224));
        _responsiveLayout.SetBounds(_status, 12,h-110,w-24,32);
        int button = (w-40)/3;
        _responsiveLayout.SetBounds(_clear, 12,h-69,button,54);
        _responsiveLayout.SetBounds(_apply, 20+button,h-69,button,54);
        _responsiveLayout.SetBounds(_cancel, 28+2*button,h-69,button,54);

        int y = 8, width = Math.Max(1,_rows.ClientSize.Width-24);
        int scroll = _rows.AutoScrollPosition.Y;
        foreach (var row in _entries) {
            row.Name.SetBounds(8,y+scroll,width,28);
            y += 30;
            row.Value.SetBounds(8,y+scroll,width,32);
            y += 42;
        }
        _rows.AutoScrollMinSize = new(0,y);
    }

    internal void CheckLayout() {
        PerformLayout();
        var controls = Controls.Cast<Control>().ToArray();
        for (int i=0;i<controls.Length;i++) {
            if (!ClientRectangle.Contains(controls[i].Bounds)) throw new InvalidOperationException("Code editor control clipped.");
            for (int j=i+1;j<controls.Length;j++)
                if (controls[i].Bounds.IntersectsWith(controls[j].Bounds)) throw new InvalidOperationException("Code editor controls overlap.");
        }
        foreach (Control control in _rows.Controls) {
            var rect = control.Bounds;
            rect.Offset(-_rows.AutoScrollPosition.X,-_rows.AutoScrollPosition.Y);
            if (rect.Left<0 || rect.Right>_rows.ClientSize.Width || rect.Top<0 || rect.Bottom>_rows.AutoScrollMinSize.Height)
                throw new InvalidOperationException("Code editor row clipped.");
        }
    }

    internal void CheckGeneration() {
        ClearCodes();
        if (!_types["Qr"].Enabled || !_types["Ean13"].Enabled || _types["Code128"].Enabled)
            throw new InvalidOperationException("The template's absent Code 128 target was not disabled.");
        _types["Qr"].Checked = true;
        Generate();
        if (_entries.Where(row=>row.Target.Symbology=="Qr").Any(row=>row.Value.Text.Length!=QrRules.Length) ||
            _entries.Where(row=>row.Target.Symbology!="Qr").Any(row=>row.Value.Text.Length!=0))
            throw new InvalidOperationException("QR was generated for an unselected target.");
        _types["Ean13"].Checked = true;
        Generate();
        _types["Qr"].Checked = false;
        Apply();
        if (DialogResult!=DialogResult.None || Applied is not {Length:>0} || Applied.Any(code=>code.Symbology!="Ean13" || !MxlConverter.ValidEan13(code.Value)))
            throw new InvalidOperationException("Only selected compatible EAN targets should have been applied.");
    }
}
