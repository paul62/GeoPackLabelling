using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PackLabelling.Contracts;

namespace PackLabelling.Labels;

public enum MxlBindingKind { Parameter, NamedText, Barcode }
// Bounds are fractions of the unrotated source preview, including page margins.
public sealed record MxlBindingTarget(string Id,string Name,MxlBindingKind Kind,
    double Left,double Top,double Right,double Bottom) {
    public override string ToString()=>Kind switch {
        MxlBindingKind.Parameter=>"Параметр: "+Name,
        MxlBindingKind.NamedText=>"Текстовая область: "+Name,
        _=>"Рисунок кода: "+Name
    };
}

// Edits only a detached profile. There is deliberately no MXL writer or filesystem access.
public sealed class MxlBindingEditor {
    private static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true};
    private readonly byte[] _bytes;
    private readonly MxlDocument _document;
    private LabelProfile _profile;
    private readonly bool _shared;
    public IReadOnlyList<MxlBindingTarget> Targets {get;}
    public MxlBindingEditor(byte[] bytes,string? profileJson=null,bool shared=false) {
        _shared=shared;
        _bytes=bytes.ToArray();_document=MxlDocument.Load(_bytes);
        _profile=profileJson is null?MxlFilePreview.ProfileFor(_document):
            JsonSerializer.Deserialize<LabelProfile>(profileJson,Json)??throw new InvalidDataException("Пустой профиль MXL.");
        _profile.Validate();Targets=Describe().AsReadOnly();
    }
    public string ProfileJson=>JsonSerializer.Serialize(_profile);
    public string QrErrorCorrection=>_profile.QrErrorCorrection;
    public string QrErrorCorrectionField=>_profile.QrErrorCorrectionField;
    public int QrQuietZoneModules=>_profile.QrQuietZoneModules;
    public Dictionary<string,string> ComputedFields=>new(_profile.ComputedFields,StringComparer.Ordinal);
    public void ConfigureComputedFields(IReadOnlyDictionary<string,string> fields) {
        var next=Copy();next.ComputedFields=new(fields,StringComparer.Ordinal);Commit(next);
    }
    public bool IsBound(MxlBindingTarget target) {
        RequireTarget(target);
        return target.Kind switch {
            MxlBindingKind.Parameter=>_profile.JobBindings.ContainsKey(target.Name),
            MxlBindingKind.NamedText=>_profile.NamedTextFields.ContainsKey(target.Name),
            _=>_profile.Barcodes.ContainsKey(target.Name)
        };
    }
    // Preserve the selected article and printer geometry; substitute only this editor's mappings.
    public ArticlePreviewData ApplyTo(ArticlePreviewData data) {
        var profile=Copy();
        if(_shared) {
            var printing=data.ProfileJson is null?profile:JsonSerializer.Deserialize<LabelProfile>(data.ProfileJson,Json)??throw new InvalidDataException("Пустой профиль MXL.");
            profile=MxlDataProfile.Read(ProfileJson).Apply(printing,_document,allowOverrides:true);
        }
        return data with{ProfileJson=JsonSerializer.Serialize(profile)};
    }
    public void ConfigureQr(string level,string source,int? quietZoneModules=null) {
        var next=Copy();next.QrErrorCorrection=level;next.QrErrorCorrectionField=source.Trim();
        if(quietZoneModules is {} margin)next.QrQuietZoneModules=margin;
        Commit(next);
    }
    public void ValidateForPrinting(){_profile.Validate();(_shared?MxlDataProfile.Read(ProfileJson).Apply(_profile,_document):_profile).ValidateNames(_document);}
    public string Source(MxlBindingTarget target) {
        RequireTarget(target);
        string? field=target.Kind switch {
            MxlBindingKind.Parameter=>target.Name,
            MxlBindingKind.NamedText=>_profile.NamedTextFields.GetValueOrDefault(target.Name),
            _=>_profile.Barcodes.GetValueOrDefault(target.Name)?.Field
        };
        return field is null?"":_profile.JobBindings.GetValueOrDefault(field,field);
    }
    public string Symbology(MxlBindingTarget target)=>_profile.Barcodes.GetValueOrDefault(target.Name)?.Symbology??"Qr";
    public void Bind(MxlBindingTarget target,string source,string symbology="Qr") {
        RequireTarget(target);source=source.Trim();
        if(source.Length is <1 or >128||source.Any(char.IsControl))throw new InvalidDataException("Укажите имя поля данных до 128 символов.");
        var next=Copy();
        if(target.Kind==MxlBindingKind.Parameter)next.JobBindings[target.Name]=source;
        else {
            string alias=Alias(target);
            next.JobBindings[alias]=source;
            if(target.Kind==MxlBindingKind.NamedText)next.NamedTextFields[target.Name]=alias;
            else {
                var old=next.Barcodes.GetValueOrDefault(target.Name);
                next.Barcodes[target.Name]=new(){Field=alias,Symbology=symbology,Rotation=old?.Rotation??0,UseCellBounds=old?.UseCellBounds??false};
            }
        }
        Commit(next);
    }
    public void Remove(MxlBindingTarget target) {
        RequireTarget(target);var next=Copy();
        if(target.Kind==MxlBindingKind.Parameter)next.JobBindings.Remove(target.Name);
        else {
            if(target.Kind==MxlBindingKind.NamedText)next.NamedTextFields.Remove(target.Name);
            else next.Barcodes.Remove(target.Name);
            string alias=Alias(target);
            if(!next.RequiredFields(_document).Contains(alias,StringComparer.Ordinal)&&!next.JobBindings.Values.Contains(alias,StringComparer.Ordinal))next.JobBindings.Remove(alias);
        }
        Commit(next);
    }
    public LabelConversion Render(ArticlePreviewData? data=null,CancellationToken ct=default,bool blankMissing=false,IReadOnlyList<PreviewCode>? codes=null) {
        if(data is null)return MxlFilePreview.Render(_bytes,ct);
        var preview=Copy();if(_shared)preview=MxlDataProfile.Read(ProfileJson).Apply(preview,_document,allowOverrides:true);var physical=MxlFilePreview.ProfileFor(_document);
        // Geometry must match hit testing, independently of the printer's rotation/DPI.
        preview.WidthMm=physical.WidthMm;preview.HeightMm=physical.HeightMm;preview.MarginMm=physical.MarginMm;
        preview.Dpi=physical.Dpi;preview.Rotation=0;preview.Language="WindowsDriver";preview.AllowFontSubstitution=true;
        return ArticleMxlPreview.Render(_bytes,data with{ProfileJson=JsonSerializer.Serialize(preview)},ct,codes,blankMissing:blankMissing).Image;
    }
    private LabelProfile Copy()=>JsonSerializer.Deserialize<LabelProfile>(ProfileJson,Json)!;
    private void Commit(LabelProfile next) {
        next.Validate();
        if(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(next))>65536)throw new InvalidDataException("Профиль MXL превышает 64 КБ.");
        _profile=next;
    }
    private void RequireTarget(MxlBindingTarget target) {
        if(!Targets.Contains(target))throw new InvalidDataException("Элемент отсутствует в открытом макете.");
    }
    private static string Alias(MxlBindingTarget target)=>"__mxl_binding_"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.Kind+":"+target.Name)))[..20];
    private List<MxlBindingTarget> Describe() {
        var result=new List<MxlBindingTarget>();var page=MxlFilePreview.ProfileFor(_document);
        int width=(int)Math.Round(page.WidthMm*page.Dpi/25.4),height=(int)Math.Round(page.HeightMm*page.Dpi/25.4);
        float margin=(float)(page.MarginMm*page.Dpi/25.4);
        float scale=(float)Math.Min((width-2*margin)/_document.WidthQuarterPoints,(height-2*margin)/_document.HeightQuarterPoints);
        float x=(float)((width-_document.WidthQuarterPoints*scale)/2),y=(float)((height-_document.HeightQuarterPoints*scale)/2);
        void Add(string id,string name,MxlBindingKind kind,double left,double top,double right,double bottom)=>
            result.Add(new(id,name,kind,(x+left*scale)/width,(y+top*scale)/height,(x+right*scale)/width,(y+bottom*scale)/height));
        void Range(string id,string name,MxlBindingKind kind,MxlRange r)=>Add(id,name,kind,
            _document.ColumnPositions[r.Left],_document.RowPositions[r.Top],_document.ColumnPositions[r.Right+1],_document.RowPositions[r.Bottom+1]);
        foreach(var cell in _document.Rows.SelectMany(r=>r.Cells)) {
            var range=_document.CellRange(cell);if(cell.Row!=range.Top||cell.Column!=range.Left)continue;
            IEnumerable<string> parameters=_document.CellValue(cell,15) switch {
                1=>string.IsNullOrWhiteSpace(cell.Text)?[]:[cell.Text],
                2=>Regex.Matches(cell.Text,@"\[([^\[\]]+)\]").Select(m=>m.Groups[1].Value).Distinct(StringComparer.Ordinal),
                _=>[]
            };
            foreach(string name in parameters)Range($"parameter/{cell.Row}/{cell.Column}/{name}",name,MxlBindingKind.Parameter,range);
        }
        foreach(var item in _document.NamedItems) {
            if(item.Range is {} r)Range("text/"+item.Name,item.Name,MxlBindingKind.NamedText,r);
            if(item.DrawingId is {} id) {
                var d=_document.Drawings.Single(d=>d.Id==id);
                Add("barcode/"+item.Name,item.Name,MxlBindingKind.Barcode,
                    _document.ColumnPositions[d.BeginColumn]+d.BeginColumnOffset,_document.RowPositions[d.BeginRow]+d.BeginRowOffset,
                    _document.ColumnPositions[d.EndColumn]+d.EndColumnOffset,_document.RowPositions[d.EndRow]+d.EndRowOffset);
            }
        }
        return result;
    }
}
