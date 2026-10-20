using PackLabelling.Contracts;
namespace PackLabelling.WinForms;

internal sealed class PreviewsPanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly LabelPreview[] _gallery=[new(UnitKind.Roll),new(UnitKind.Pallet),new(UnitKind.Pallet)];
    private readonly LabelPreview _focused=new(UnitKind.Roll);
    private readonly Button _back=Theme.Button("ВСЕ МАКЕТЫ");
    private readonly Label _heading=Theme.Label("ПРОСМОТР",24);
    private readonly TextBox _notes=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(18),BackColor=Theme.Widget};
    private LabelPreviewImage? _selected;
    public PreviewsPanel(EquipmentClient client) {
        _client=client;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;Name="PreviewsPage";
        Controls.AddRange([.._gallery,_focused,_heading,_notes,_back]);
        foreach(var view in _gallery)view.Click+=(_,_)=>{if(view.Preview is {} image)ShowImage(image);};
        _back.Click+=(_,_)=>{_selected=null;UpdateMode();};UpdateMode();
    }
    public void ShowImage(LabelPreviewImage image) {
        _selected=image;_focused.ShowPreview(image);
        _heading.Text=$"{DisplayNames.Marker(image.Info.Marker)} · {image.Info.UnitNumber}";
        _notes.Text=$"Задание: {image.Info.JobId}\r\nPRN SHA-256: {image.Info.PrnSha256}\r\n"+string.Join("\r\n",image.Info.Warnings);
        UpdateMode();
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
        bool focused=_selected is not null;
        foreach(var view in _gallery)view.Visible=!focused;
        _focused.Visible=focused;_back.Visible=focused;_notes.Visible=focused;
        if(!focused)_heading.Text="ПРОСМОТР · РУЛОН / ПОДДОН 1 / ПОДДОН 2";
        PerformLayout();
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_gallery is null)return;
        _heading.SetBounds(12,8,Math.Max(1,Width-292),48);_back.SetBounds(Width-268,8,256,56);
        int width=Math.Max(1,(Width-48)/3);
        for(int i=0;i<_gallery.Length;i++)_gallery[i].SetBounds(12+i*(width+12),76,width,Math.Max(1,Height-88));
        _focused.SetBounds(12,76,Math.Max(1,Width-24),Math.Max(1,Height-202));
        _notes.SetBounds(12,Math.Max(100,Height-114),Math.Max(1,Width-24),102);
    }
}
