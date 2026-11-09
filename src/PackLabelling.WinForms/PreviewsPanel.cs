using PackLabelling.Contracts;
using PackLabelling.Labels;
namespace PackLabelling.WinForms;

internal sealed class PreviewsPanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly LabelPreview[] _gallery=[new(UnitKind.Roll),new(UnitKind.Pallet),new(UnitKind.Pallet)];
    private readonly LabelPreview _focused=new(UnitKind.Roll);
    private readonly Button _back=Theme.Button("ВСЕ МАКЕТЫ");
    private readonly Button _openMxl=Theme.Button("ОТКРЫТЬ MXL"),_openPrn=Theme.Button("ОТКРЫТЬ PRN");
    private bool _loading;
    private readonly CancellationTokenSource _filesStop=new();
    private readonly Label _heading=Theme.Label("ПРОСМОТР",24);
    private readonly TextBox _notes=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(18),BackColor=Theme.Widget};
    private LabelPreviewImage? _selected;
    private string? _fileError;
    public PreviewsPanel(EquipmentClient client) {
        _client=client;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;Name="PreviewsPage";
        Controls.AddRange([.._gallery,_focused,_heading,_notes,_back,_openMxl,_openPrn]);
        foreach(var view in _gallery)view.Click+=(_,_)=>{if(view.Preview is {} image)ShowImage(image);};
        _back.Click+=(_,_)=>{_selected=null;_fileError=null;UpdateMode();};UpdateMode();
        _openMxl.Click+=async(_,_)=>await OpenFileAsync(false);
        _openPrn.Click+=async(_,_)=>await OpenFileAsync(true);
    }
    public void ShowImage(LabelPreviewImage image) {
        _fileError=null;
        _focused.FileCaption=null;
        _selected=image;_focused.ShowPreview(image);
        _heading.Text=$"{DisplayNames.Marker(image.Info.Marker)} · {image.Info.UnitNumber}";
        _notes.Text=string.Join("\r\n",image.Info.Warnings);
        UpdateMode();
    }
    private async Task OpenFileAsync(bool prn) {
        if(_loading)return;
        using var dialog=new OpenFileDialog {Title=prn?"Открыть PRN для просмотра":"Открыть MXL для просмотра",Filter=prn?"Файл печати PRN (*.prn)|*.prn":"Макет 1С MXL (*.mxl)|*.mxl",CheckFileExists=true,Multiselect=false,RestoreDirectory=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        _loading=true;_openMxl.Enabled=_openPrn.Enabled=false;
        try {
            string path=dialog.FileName;var ct=_filesStop.Token;
            var image=await Task.Run(async()=> {
                await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                int limit=prn?PrnPreview.MaximumBytes:5*1024*1024;
                if(stream.Length<1||stream.Length>limit)throw new InvalidDataException(prn?"PRN должен иметь размер до 20 МБ.":"MXL должен иметь размер до 5 МБ.");
                byte[] bytes=new byte[checked((int)stream.Length)];await stream.ReadExactlyAsync(bytes,ct);
                byte[] png;int width,height,dpi;string language;string[] warnings;
                if(prn) {var decoded=PrnPreview.Decode(bytes);png=decoded.Png();width=decoded.Raster.Width;height=decoded.Raster.Height;dpi=0;language=decoded.Language;warnings=["Просмотр растра PRN. Физический размер зависит от разрешения принтера."];}
                else {var converted=MxlFilePreview.Render(bytes,ct);png=converted.Png;width=converted.Raster.Width;height=converted.Raster.Height;dpi=203;language="MXL";warnings=["Просмотр исходного MXL. Номера в квадратных скобках обозначают параметры из списка ниже. Данные артикула не подставляются.",..converted.Warnings];}
                return new LabelPreviewImage(new(Guid.NewGuid(),MarkerId.Roll,Path.GetFileName(path),"","",0,DateTimeOffset.UtcNow,width,height,dpi,0,language,warnings,LabelIdentity.Hash(bytes),LabelIdentity.Hash(png)),png);
            },ct);
            if(IsDisposed)return;
            ShowImage(image);_heading.Text=Path.GetFileName(path);_focused.FileCaption=Path.GetFileName(path)+" · "+image.Info.Language;
            _focused.Invalidate();
        } catch(OperationCanceledException) when(_filesStop.IsCancellationRequested) {}
          catch(Exception ex){if(!IsDisposed){_fileError="Не удалось открыть файл: "+ex.Message;_selected=null;_focused.FileCaption=null;_focused.ShowPreview(null,_fileError);_notes.Text="";_heading.Text="ОШИБКА ПРОСМОТРА";UpdateMode();}}
        finally{if(!IsDisposed){_loading=false;_openMxl.Enabled=_openPrn.Enabled=true;}}
    }
    public void UpdateSnapshot(UiSnapshot? snapshot,bool online) {
        for(int i=0;i<_gallery.Length;i++) {
            var marker=(MarkerId)i;var unit=marker==MarkerId.Roll?snapshot?.Roll:snapshot?.Pallet;
            var info=snapshot?.Previews?.SingleOrDefault(p=>p.Marker==marker);
            if(!online||unit is null||info is null||info.UnitSha256!=LabelIdentity.UnitHash(unit))_gallery[i].ShowPreview(null);
            else {var image=_client.CachedPreview(info.JobId);_gallery[i].ShowPreview(image,image is null?"Загрузка сохранённого отпечатка…":null);}
        }
    }
    private void UpdateMode() {
        bool focused=_selected is not null||_fileError is not null;
        foreach(var view in _gallery)view.Visible=!focused;
        _focused.Visible=focused;_back.Visible=focused;_notes.Visible=focused&&!string.IsNullOrWhiteSpace(_notes.Text);
        if(!focused)_heading.Text="ПРОСМОТР · РУЛОН / ПОДДОН 1 / ПОДДОН 2";
        PerformLayout();
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_gallery is null)return;
        _heading.SetBounds(12,8,Math.Max(1,Width-800),48);_back.SetBounds(Width-268,8,256,56);
        _openMxl.SetBounds(Width-788,8,248,56);_openPrn.SetBounds(Width-528,8,248,56);
        int width=Math.Max(1,(Width-48)/3);
        for(int i=0;i<_gallery.Length;i++)_gallery[i].SetBounds(12+i*(width+12),76,width,Math.Max(1,Height-88));
        _focused.SetBounds(12,76,Math.Max(1,Width-24),Math.Max(1,Height-(_notes.Visible?202:88)));
        _notes.SetBounds(12,Math.Max(100,Height-114),Math.Max(1,Width-24),102);
    }
    protected override void Dispose(bool disposing){if(disposing){_filesStop.Cancel();_filesStop.Dispose();}base.Dispose(disposing);}
}

