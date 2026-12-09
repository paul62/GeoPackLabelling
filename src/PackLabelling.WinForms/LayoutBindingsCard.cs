using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed partial class LayoutBindingsCard : UserControl {
    private EquipmentClient _client=null!;
    private CancellationToken _stop;
    private MarkerId _marker;
    private string _caption="";
    private string _root="";
    private EquipmentOptions? _options;
    private ArticlePreviewData? _data;
    private MxlBindingEditor? _model;
    private string? _saved;
    private byte[]? _bytes;
    private PreviewCode[] _codes=[];
    private int _savedBlow;
    private WindowsMediaFormat? _savedMedia;
    private WindowsMediaFormat? SelectedMedia=>(_media.SelectedItem as MediaChoice)?.Format;
    private sealed record MediaChoice(WindowsMediaFormat? Format) {
        public override string ToString()=>Format?.ToString()??"По умолчанию";
    }
    private bool _updating,_printing;
    private int _render;
    private LabelPreviewImage? _image;
    internal bool Dirty=>_model is not null&&(_model.ProfileJson!=_saved||_blow.Value!=_savedBlow||SelectedMedia!=_savedMedia);
    private bool CanEdit=>!_client.IsFormTest&&WindowsRegistrySettings.IsAdministrator;

    public LayoutBindingsCard()=>InitializeComponent();

    internal void Connect(EquipmentClient client,CancellationToken stop,MarkerId marker,string caption) {
        _client=client;_stop=stop;_marker=marker;_caption=caption;_title.Text=caption;
        _bindings.ReadOnly=!CanEdit;
        _preview.TargetSelected+=target=>{
            var row=_bindings.Rows.Cast<DataGridViewRow>().FirstOrDefault(item=>
                item.Tag is MxlBindingTarget field&&field.Kind==target.Kind&&field.Name==target.Name);
            if(row is not null)_bindings.CurrentCell=row.Cells[0];
        };
        _bindings.SelectionChanged+=(_,_)=>{
            _preview.Selected=_bindings.CurrentRow?.Tag as MxlBindingTarget;
            _preview.Invalidate();
        };
        _bindings.CurrentCellDirtyStateChanged+=(_,_)=>{
            if(_bindings.IsCurrentCellDirty)_bindings.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _bindings.CellValueChanged+=async(_,e)=>{
            if(_updating||!CanEdit||e.RowIndex<0||e.ColumnIndex!=1||_model is not {} model)return;
            var row=_bindings.Rows[e.RowIndex];
            if(row.Tag is not MxlBindingTarget target)return;
            string source=Convert.ToString(row.Cells[1].Value)??"";
            try {
                if(source.Length==0)model.Remove(target);
                else model.Bind(target,source,source=="EAN13"||source.StartsWith("EANCode",StringComparison.Ordinal)?"Ean13":
                    source==LogisticsRules.PayloadField?"Code128":model.Symbology(target));
                _codes=[];UpdateValues();
                await RenderAsync();
            } catch(Exception ex){ShowWarning(ex.Message);}
        };
        _editFields.Click+=async(_,_)=>{
            if(!CanEdit||_model is not {} model)return;
            using var form=new CustomFieldsForm(model.ComputedFields,_data?.Fields);
            if(form.ShowDialog(this)!=DialogResult.OK||form.Applied is null)return;
            try {model.ConfigureComputedFields(form.Applied);FillRows();await RenderAsync();}
            catch(Exception ex){ShowWarning(ex.Message);}
        };
        _rotate.Click+=(_,_)=>_preview.Rotate();
        _samples.Click+=async(_,_)=>{
            if(_model is not {} model||_bytes is not {} bytes||_data is not {} data)return;
            try {
                var edited=model.ApplyTo(data);
                using var dialog=new PreviewCodeEditor(MxlCodePreview.Describe(bytes,edited,_codes),edited,_codes);
                dialog.ShowDialog(this);
                if(dialog.Applied is not {} codes)return;
                _codes=codes;
                await RenderAsync();
            } catch(Exception ex){if(!IsDisposed)ShowWarning(ex.Message);}
        };
        _blow.ValueChanged+=(_,_)=>UpdateApply();
        _media.SelectionChangeCommitted+=(_,_)=>UpdateApply();
        _qrLevel.SelectionChangeCommitted+=async(_,_)=>await ChangeQrAsync();
        _qrMargin.ValueChanged+=async(_,_)=>await ChangeQrAsync();
        _erpQr.CheckedChanged+=async(_,_)=>await ChangeQrAsync();
        _fonts.Click+=async(_,_)=>{
            if(_model is not {} model||_bytes is not {} bytes||_data is not {} data)return;
            _fonts.Enabled=false;
            try {
                var profile=System.Text.Json.JsonSerializer.Deserialize<LabelProfile>(model.ApplyTo(data).ProfileJson!)!;
                ShowWarning(await WindowsLabelFonts.InstallForTemplateAsync(this,bytes,profile)??"");
            }
            catch(Exception ex){if(!IsDisposed)ShowWarning(ex.Message);}
            finally{if(!IsDisposed)_fonts.Enabled=_model is not null;}
        };
        _save.Click+=(_,_)=>{
            if(!CanEdit||_model is not {} model||_options is null||_data?.TemplateFile is not {} file)return;
            try {
                var bindings=new MxlProfileFiles.TemplateBindings(MxlDataProfile.Read(model.ProfileJson),(int)_blow.Value,SelectedMedia);
                MxlProfileFiles.SaveForTemplate(_options,_root,file,bindings);
                _saved=model.ProfileJson;_savedBlow=bindings.BlowAfterSensorMs;_savedMedia=bindings.WindowsMedia;
                UpdateApply();
            } catch(Exception ex){ShowWarning(ex.Message);}
        };
        _print.Click+=async(_,_)=>{
            if(_printing||_image is not {} image)return;
            _printing=true;_print.Enabled=false;
            try {
                string? error=await ConfiguredPreviewPrinting.PrintAsync(this,_client,image with {Info=image.Info with {WindowsMedia=SelectedMedia}},image.Info.Dpi,_stop);
                if(!IsDisposed&&error is not null)ShowWarning(error);
            } finally {_printing=false;if(!IsDisposed)_print.Enabled=_image is not null;}
        };
        Unavailable("");
    }

    internal async Task LoadAsync(ArticlePreviewData data,byte[] bytes,EquipmentOptions options,string root) {
        _data=data;_bytes=bytes;_options=options;_root=root;_codes=[];
        _model=new(bytes,data.ProfileJson,shared:true);
        _saved=_model.ProfileJson;
        string file=data.TemplateFile!;
        var saved=MxlProfileFiles.ReadForTemplate(options,TemplateStorage.Resolve(options,root),file);
        _savedBlow=saved?.BlowAfterSensorMs??MxlDataProfiles.BlowAfterSensorMs(options,file);
        _savedMedia=saved is null?MxlDataProfiles.WindowsMedia(options,file):saved.WindowsMedia;
        _updating=true;
        try {
            _blow.Value=_savedBlow;
            _qrLevel.SelectedItem=_model.QrErrorCorrection;
            _qrMargin.Value=_model.QrQuietZoneModules;
            _erpQr.Checked=_model.QrErrorCorrectionField.Length>0;
            SetMediaChoices([]);
        } finally {_updating=false;}
        _title.Text=_caption+" · "+Path.GetFileName(file);
        _preview.Targets=_model.Targets;
        _formats.Enabled=CanEdit;
        _qrOptions.Enabled=CanEdit&&_model.Targets.Any(t=>t.Kind==MxlBindingKind.Barcode);
        _fonts.Enabled=_rotate.Enabled=true;
        _samples.Enabled=_model.Targets.Any(t=>t.Kind==MxlBindingKind.Barcode);
        FillRows();
        await Task.WhenAll(RenderAsync(),ReadMediaAsync(options));
    }

    internal void Unavailable(string message) {
        _render++;
        _data=null;_bytes=null;_model=null;_image=null;_title.Text=_caption;
        _preview.ClearImage();_preview.Targets=[];
        _bindings.Rows.Clear();
        _save.Enabled=_print.Enabled=_editFields.Enabled=_formats.Enabled=_qrOptions.Enabled=_fonts.Enabled=_rotate.Enabled=_samples.Enabled=false;
        ShowWarning(message);
    }

    private async Task ChangeQrAsync() {
        if(_updating||!CanEdit||_model is not {} model)return;
        try {
            string source=_erpQr.Checked?(model.QrErrorCorrectionField.Length>0?model.QrErrorCorrectionField:"QRErrorCorrection"):"";
            model.ConfigureQr((string?)_qrLevel.SelectedItem??"M",source,(int)_qrMargin.Value);
            UpdateApply();
            await RenderAsync();
        } catch(Exception ex){if(!IsDisposed)ShowWarning(ex.Message);}
    }

    private async Task ReadMediaAsync(EquipmentOptions options) {
        _media.Enabled=false;
        if(!CanEdit)return;
        var queues=options.Markers.Where(marker=>(marker.Id==MarkerId.Roll)==(_marker==MarkerId.Roll)&&
            marker.Transport=="WindowsDriver"&&!string.IsNullOrWhiteSpace(marker.WindowsPrinterName))
            .Select(marker=>marker.WindowsPrinterName).Distinct(StringComparer.OrdinalIgnoreCase);
        var reads=queues.Select(async queue=>{
            try {return await Task.Run(()=>WindowsPrintMedia.List(queue)).WaitAsync(TimeSpan.FromSeconds(4),_stop);}
            catch(Exception){return Array.Empty<WindowsMediaFormat>();}
        });
        var formats=await Task.WhenAll(reads);
        if(IsDisposed||_stop.IsCancellationRequested)return;
        SetMediaChoices(formats.SelectMany(value=>value));
        _media.Enabled=_media.Items.Count>1;
    }

    private void SetMediaChoices(IEnumerable<WindowsMediaFormat> formats) {
        var choices=formats.Select(format=>new MediaChoice(format)).Append(new MediaChoice(_savedMedia)).Where(choice=>choice.Format is not null)
            .Distinct().OrderBy(choice=>choice.Format!.Name,StringComparer.CurrentCultureIgnoreCase).Cast<object>().ToArray();
        _media.Items.Clear();
        _media.Items.Add(new MediaChoice(null));
        _media.Items.AddRange(choices);
        _media.SelectedItem=new MediaChoice(_savedMedia);
    }

    private void UpdateApply(){if(!_updating)_save.Enabled=CanEdit&&Dirty;}

    private void FillRows() {
        if(_data is not {} data||_model is not {} model)return;
        var fields=data.Fields.Keys.Concat(ArticleFields.All.Select(f=>f.Name)).Concat(model.ComputedFields.Keys)
            .Append("УникКод").Append(QrRules.VariablePartField).Append(LogisticsRules.PayloadField).Append("").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        _updating=true;
        try {
            _bindings.Rows.Clear();
            foreach(var target in model.Targets.DistinctBy(target=>(target.Kind,target.Name))) {
                int index=_bindings.Rows.Add();
                var row=_bindings.Rows[index];
                row.Tag=target;
                row.Cells[0].Value=target.Name;
                string source=model.Source(target);
                var cell=(DataGridViewComboBoxCell)row.Cells[1];
                cell.Items.AddRange(fields.Append(source).Distinct(StringComparer.Ordinal).Cast<object>().ToArray());
                cell.Value=source;
            }
        } finally {_updating=false;}
        _editFields.Enabled=CanEdit;
        UpdateValues();
    }

    private void UpdateValues() {
        if(_data is not {} data||_model is not {} model)return;
        var computed=SubstitutionFields.Evaluate(model.ComputedFields,data.Fields,preview:true,blankMissing:true);
        var amber=Color.FromArgb(128,80,23);
        foreach(DataGridViewRow row in _bindings.Rows) {
            string key=Convert.ToString(row.Cells[1].Value)??"";
            string? value=computed.Fields.GetValueOrDefault(key);
            row.Cells[2].Value=string.IsNullOrWhiteSpace(value)?"Пусто":value;
            row.Cells[2].Style.ForeColor=string.IsNullOrWhiteSpace(value)?amber:Theme.Ink;
        }
        ShowWarning(computed.Missing.Length>0?"Пустые поля: "+string.Join(", ",computed.Missing):"");
        UpdateApply();
    }

    private async Task RenderAsync() {
        if(_data is not {} data||_model is not {} model||_bytes is not {} bytes)return;
        int render=++_render;
        _image=null;_print.Enabled=false;
        try {
            var edited=model.ApplyTo(data);
            var codes=_codes;
            var (canvas,result)=await Task.Run(()=>(model.Render(data,_stop,blankMissing:true,codes:codes),
                ArticleMxlPreview.Render(bytes,edited,_stop,codes,blankMissing:true)),_stop);
            if(IsDisposed||render!=_render)return;
            var png=result.Image;
            var info=new LabelPreviewInfo(Guid.NewGuid(),_marker,data.TemplateFile??"",data.Product.Code,"",0,DateTimeOffset.UtcNow,
                png.Raster.Width,png.Raster.Height,result.Dpi,result.Rotation,"MXL",[],"",LabelIdentity.Hash(png.Png),
                WindowsMedia:SelectedMedia);
            _image=new(info,png.Png);
            _preview.ShowImage(canvas.Png);
            if(result.MissingFields.Length>0)ShowWarning("Пустые поля: "+string.Join(", ",result.MissingFields));
            _print.Enabled=!_printing;
        } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed&&render==_render){_preview.ClearImage();ShowWarning(ex.Message);}}
    }

    internal void CheckLayout() {
        LayoutAudit.Check(_layout);
        LayoutAudit.Check(_header);
        LayoutAudit.Check(_actions);
        if(_rotate.Size!=_print.Size||_rotate.Top!=_print.Top||_rotate.Bottom>_header.ClientSize.Height||
            _actions.Controls.OfType<Button>().Any(button=>button.Size!=_save.Size)||
            TextRenderer.MeasureText(_editFields.Text,_editFields.Font).Width>_editFields.Width-8)
            throw new InvalidOperationException("Layout actions are clipped or different sizes.");
    }

    private void ShowWarning(string message) {
        _warning.Text=message;
        _warning.ForeColor=Color.FromArgb(128,80,23);
    }
}
