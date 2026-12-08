using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.WinForms;

internal sealed partial class MxlBindingsForm
{
    private sealed record MediaChoice(WindowsMediaFormat? Format)
    {
        public override string ToString()=>Format?.ToString()??"По умолчанию";
    }

    private const int MediaRow=9;
    private readonly Dictionary<string,Task<WindowsMediaFormat[]>> _mediaRequests=new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string,WindowsMediaFormat> _windowsMedia=new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string,WindowsMediaFormat> _savedWindowsMedia=new(StringComparer.OrdinalIgnoreCase);
    private EquipmentOptions? _mediaOptions;
    private Action<IReadOnlyDictionary<string,WindowsMediaFormat>>? _saveWindowsMedia;
    private bool _refreshingMedia;
    private bool _mediaChanged;
    private int _mediaVersion;

    private void InitializeMedia(EquipmentOptions? options,Action<IReadOnlyDictionary<string,WindowsMediaFormat>>? save)
    {
        _mediaOptions=options;
        _saveWindowsMedia=_canEditBindings?save:null;
        if(options is not null)
        {
            _windowsMedia=options.MxlTemplateWindowsMedia.ToDictionary(
                row=>MxlDataProfiles.TemplateKey(row.Key),row=>row.Value,StringComparer.OrdinalIgnoreCase);
            _savedWindowsMedia=new(_windowsMedia,StringComparer.OrdinalIgnoreCase);
        }
        _paperFormat.SelectedIndexChanged+=(_,_)=>ChangeMedia();
        _paperFormat.Enabled=false;
    }

    private WindowsMediaFormat? SelectedMedia => _templateFile is {} file&&_mediaOptions is not null?
        _windowsMedia.GetValueOrDefault(MxlDataProfiles.TemplateKey(file)):null;

    private async Task RefreshMediaAsync()
    {
        int version=++_mediaVersion;
        bool roll=_editorMarker==MarkerId.Roll;
        string[] queues=_mediaOptions?.Markers.Where(marker=>marker.Transport=="WindowsDriver"&&
            (marker.Id==MarkerId.Roll)==roll&&!string.IsNullOrWhiteSpace(marker.WindowsPrinterName))
            .Select(marker=>marker.WindowsPrinterName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()??[];
        bool visible=_mediaOptions is not null&&_templateFile is not null&&(queues.Length>0||SelectedMedia is not null);
        _mediaRow.Visible=visible;
        _left.RowStyles[MediaRow].Height=visible?40:0;
        _paperFormat.Enabled=false;
        if(!visible)return;
        SetMediaChoices([]);
        if(_saveWindowsMedia is null||queues.Length==0)return;
        var results=await Task.WhenAll(queues.Select(ReadMediaAsync));
        if(IsDisposed||_stop.IsCancellationRequested||version!=_mediaVersion)return;
        var choices=results.SelectMany(list=>list).Distinct().OrderBy(form=>form.Name,StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(form=>form.WidthTenthsMm).ThenBy(form=>form.HeightTenthsMm).ToArray();
        SetMediaChoices(choices);
        _paperFormat.Enabled=_paperFormat.Items.Count>1;
    }

    private async Task<WindowsMediaFormat[]> ReadMediaAsync(string queue)
    {
        if(!_mediaRequests.TryGetValue(queue,out var request))
            _mediaRequests[queue]=request=Task.Run(()=>WindowsPrintMedia.List(queue));
        try{return await request.WaitAsync(TimeSpan.FromSeconds(4),_stop.Token);}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            if(request.IsFaulted)_mediaRequests.Remove(queue);
            return [];
        }
    }

    private void SetMediaChoices(WindowsMediaFormat[] formats)
    {
        var selected=SelectedMedia;
        if(selected is not null&&!formats.Contains(selected))formats=[selected,..formats];
        _refreshingMedia=true;
        try
        {
            _paperFormat.Items.Clear();
            _paperFormat.Items.Add(new MediaChoice(null));
            _paperFormat.Items.AddRange(formats.Select(form=>(object)new MediaChoice(form)).ToArray());
            _paperFormat.SelectedItem=new MediaChoice(selected);
        }
        finally{_refreshingMedia=false;}
    }

    private void ChangeMedia()
    {
        if(_refreshingMedia||_saveWindowsMedia is null||_templateFile is null||_paperFormat.SelectedItem is not MediaChoice choice)return;
        string key=MxlDataProfiles.TemplateKey(_templateFile);
        if(choice.Format is {} format)_windowsMedia[key]=format;
        else _windowsMedia.Remove(key);
        _mediaChanged=_windowsMedia.Count!=_savedWindowsMedia.Count||
            _windowsMedia.Any(row=>_savedWindowsMedia.GetValueOrDefault(row.Key)!=row.Value);
        UpdateApplyButton();
    }

    private void SaveMedia()
    {
        if(!_mediaChanged||_saveWindowsMedia is null)return;
        _saveWindowsMedia(_windowsMedia);
        _savedWindowsMedia=new(_windowsMedia,StringComparer.OrdinalIgnoreCase);
        _mediaChanged=false;
    }
}
