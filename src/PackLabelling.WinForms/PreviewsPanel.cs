using PackLabelling.Contracts;
using PackLabelling.Labels;
using PackLabelling.Infrastructure;
namespace PackLabelling.WinForms;

internal sealed class PreviewsPanel : UserControl {
    private readonly EquipmentClient _client;
    private readonly LabelPreview[] _gallery=[new(UnitKind.Roll),new(UnitKind.Pallet),new(UnitKind.Pallet)];
    private readonly LabelPreview _focused=new(UnitKind.Roll){Compact=true,FileCaption="Макет"};
    private readonly Panel _actions=new(){AutoScroll=true,Name="PreviewActions"};
    private readonly Button _back=Theme.Button("ВСЕ МАКЕТЫ"),_openMxl=Theme.Button("ОТКРЫТЬ MXL"),_openPrn=Theme.Button("ОТКРЫТЬ PRN"),_print=Theme.Button("ПЕЧАТЬ");
    private readonly Button _editCodes=Theme.Button("ШТРИХКОДЫ И QR");
    private readonly Button _bindings=Theme.Button("ПРИВЯЗКИ ПОЛЕЙ");
    private readonly Button _rotate=Theme.Button("ПОВЕРНУТЬ ВИД · 90°");
    private string? _bindingProfile;
    private PreviewCode[] _codes=[];
    private readonly Button _fill=Theme.Button("ЗАПОЛНИТЬ ШАБЛОН ДАННЫМИ"),_source=Theme.Button("ИСХОДНЫЙ МАКЕТ");
    private MarkerId PreviewMarker=>_data?.Marker??MarkerId.Roll;
    private readonly ComboBox _prnDpi=new(){DropDownStyle=ComboBoxStyle.DropDownList,Font=Theme.Font(20)};
    private readonly Label _heading=Theme.Label("ПРОСМОТР",24),_article=Theme.Label("",18);
    private readonly TextBox _notes=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Theme.Font(18),BackColor=Theme.Widget};
    private readonly CancellationTokenSource _filesStop=new();
    private LabelPreviewImage? _selected;private ArticlePreviewData? _data;
    private byte[]? _mxl;private string? _fileError,_fileName;private bool _loading,_online;
    public PreviewsPanel(EquipmentClient client) {
        _client=client;AutoScaleMode=AutoScaleMode.None;BackColor=Theme.Canvas;Name="PreviewsPage";
        _heading.Font=Theme.Font(20);_heading.AutoEllipsis=true;
        _article.AutoEllipsis=true;
        foreach(var button in new[]{_back,_openMxl,_openPrn,_print,_source,_editCodes,_bindings,_rotate})button.Font=Theme.Font(18);
        _fill.Text="ЗАПОЛНИТЬ ШАБЛОН\nДАННЫМИ";_fill.Font=Theme.Font(18);
        _notes.Font=Theme.Font(16);
        _prnDpi.Items.AddRange(["Выберите DPI PRN","203 dpi","300 dpi","406 dpi"]);_prnDpi.SelectedIndex=0;
        Controls.AddRange([.._gallery,_focused,_actions]);
        _actions.Controls.AddRange([_heading,_notes,_back,_openMxl,_openPrn,_print,_fill,_source,_article,_prnDpi,_editCodes,_bindings,_rotate]);
        _actions.ClientSizeChanged+=(_,_)=>PerformLayout();
        foreach(var view in _gallery)view.Click+=(_,_)=>{if(view.Preview is {} image)ShowImage(image);};
        _back.Click+=(_,_)=>{_selected=null;_fileError=null;_mxl=null;_data=null;_fileName=null;_bindingProfile=null;_codes=[];UpdateMode();};
        _openMxl.Click+=async(_,_)=>await OpenFileAsync(false);_openPrn.Click+=async(_,_)=>await OpenFileAsync(true);
        _fill.Click+=async(_,_)=>await FillAsync();_source.Click+=async(_,_)=>{_data=null;_codes=[];await RenderMxlAsync();};
        _editCodes.Click+=async(_,_)=>await EditCodesAsync();
        _bindings.Click+=async(_,_)=>await EditBindingsAsync();
        _rotate.Click+=(_,_)=>{_focused.RotateView();_rotate.Text="ПОВЕРНУТЬ ВИД · "+_focused.ViewRotation+"°";};
        _print.Click+=(_,_)=>Print();_prnDpi.SelectedIndexChanged+=(_,_)=>UpdateMode();UpdateMode();
    }
    public void ShowImage(LabelPreviewImage image) {
        _mxl=null;_data=null;_codes=[];_fileName=null;_bindingProfile=null;ResetOrientation();Show(image,$"{DisplayNames.Marker(image.Info.Marker)} · {image.Info.UnitNumber}");
    }
    private void ResetOrientation(){_focused.ResetView();_rotate.Text="ПОВЕРНУТЬ ВИД · 90°";}
    private void Show(LabelPreviewImage image,string caption) {
        _fileError=null;_selected=image;_focused.FileCaption=caption+" · "+image.Info.Language;_focused.ShowPreview(image);
        _heading.Text=caption+(image.Info.Warnings.Length>0?"\nЕсть замечания":"");_notes.Text=string.Join("\r\n",image.Info.Warnings);
        if(image.Info.Dpi is 203 or 300 or 406)_notes.Text+="\r\nРазмер печати: "+PhysicalSize;
        _focused.Invalidate();UpdateMode();
    }
    private async Task OpenFileAsync(bool prn) {
        if(_loading)return;
        using var dialog=new OpenFileDialog{Title=prn?"Открыть PRN для просмотра":"Открыть MXL для просмотра",Filter=prn?"Файл печати PRN (*.prn)|*.prn":"Макет 1С MXL (*.mxl)|*.mxl",CheckFileExists=true,Multiselect=false,RestoreDirectory=true,
            InitialDirectory=Directory.Exists(TemplateStorage.SharedDirectory)?TemplateStorage.SharedDirectory:""};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        _loading=true;UpdateMode();
        try {
            var ct=_filesStop.Token;string path=dialog.FileName;
            byte[] bytes=await Task.Run(async()=> {
                await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);int limit=prn?PrnPreview.MaximumBytes:5*1024*1024;
                if(stream.Length<1||stream.Length>limit)throw new InvalidDataException(prn?"PRN должен иметь размер до 20 МБ.":"MXL должен иметь размер до 5 МБ.");
                byte[] buffer=new byte[checked((int)stream.Length)];await stream.ReadExactlyAsync(buffer,ct);return buffer;
            },ct);
            if(IsDisposed)return;_fileName=Path.GetFileName(path);_data=null;_codes=[];_bindingProfile=null;ResetOrientation();_mxl=prn?null:bytes;
            if(!prn){await RenderMxlCoreAsync();return;}
            var decoded=await Task.Run(()=>PrnPreview.Decode(bytes),ct);if(IsDisposed)return;
            byte[] png=decoded.Png();_prnDpi.SelectedIndex=0;
            Show(Image(bytes,png,decoded.Raster.Width,decoded.Raster.Height,0,"PRN · "+decoded.Language,["Просмотр растра PRN. Перед печатью выберите исходное разрешение растра в списке DPI."]),_fileName);
        } catch(OperationCanceledException) when(_filesStop.IsCancellationRequested) { }
          catch(Exception ex){Error(ex.Message);}
        finally{if(!IsDisposed){_loading=false;UpdateMode();}}
    }
    private async Task FillAsync() {
        if(_loading||_mxl is null||!_online)return;
        using var picker=new ArticlePreviewPicker(_client,PreviewMarker,_fileName);
        if(picker.ShowDialog(this)!=DialogResult.OK||picker.Selected is null)return;
        _data=picker.Selected;_codes=[];await RenderMxlAsync();
    }
    private async Task EditCodesAsync() {
        if(_loading||_mxl is null)return;
        try {
            using var editor=new PreviewCodeEditor(MxlCodePreview.Describe(_mxl,BindingData),BindingData,_codes);
            editor.ShowDialog(this);
            if(editor.Applied is not {} applied)return;
            _codes=applied;await RenderMxlAsync();
        } catch(Exception ex){_notes.Text="Коды: "+ex.Message;UpdateMode();}
    }
    private static string PreviewArticleKey(ArticlePreviewData data)=>data.Fields.GetValueOrDefault("ProductEKN")??data.Product.Code;
    private static string PreviewBatch(ArticlePreviewData data)=>data.Product.BatchDate==DateOnly.MinValue?"":$" · партия {data.Product.Batch} от {data.Product.BatchDate:dd.MM.yyyy}";
    private ArticlePreviewData? BindingData=>_data is null?null:_bindingProfile is null?_data:
        new MxlBindingEditor(_mxl!,_bindingProfile,shared:true).ApplyTo(_data);
    private async Task EditBindingsAsync() {
        if(_loading||_mxl is null)return;
        try {
            string? profile=_bindingProfile??_data?.ProfileJson;
            using var editor=new MxlBindingsForm(_mxl,profile,_client,PreviewMarker,_fileName??"MXL",shared:true,data:_data,preview:true,templateFile:_fileName);
            editor.ShowDialog(this);
            if(editor.Applied is not {} applied)return;
            _mxl=applied.TemplateBytes;_fileName=applied.TemplateFile??_fileName;_bindingProfile=applied.ProfileJson;_data=applied.PreviewData;_codes=[];
            await RenderMxlAsync();
        } catch(Exception ex){_notes.Text="Привязки: "+ex.Message;UpdateMode();}
    }
    private async Task RenderMxlAsync() {
        if(_loading||_mxl is null)return;_loading=true;UpdateMode();
        try{await RenderMxlCoreAsync();}
        catch(OperationCanceledException) when(_filesStop.IsCancellationRequested) { }
        catch(Exception ex){Error(ex.Message);}
        finally{if(!IsDisposed){_loading=false;UpdateMode();}}
    }
    private async Task RenderMxlCoreAsync() {
        byte[] bytes=_mxl??throw new InvalidOperationException("Откройте MXL.");var data=BindingData;var codes=_codes.ToArray();string name=_fileName??"MXL";var ct=_filesStop.Token;
        var rendered=await Task.Run(()=> {
            if(codes.Length>0){var manual=MxlCodePreview.Render(bytes,data,codes,ct);return (Image:manual.Image,Dpi:manual.Dpi);}
            if(data is null)return (Image:MxlFilePreview.Render(bytes,ct),Dpi:203);
            var result=ArticleMxlPreview.Render(bytes,data,ct);return (Image:result.Image,Dpi:result.Dpi);
        },ct);
        if(IsDisposed)return;
        string note=data is null?"Исходный MXL. Номера в квадратных скобках обозначают параметры; данные артикула не подставлены.":
            $"Данные {(data.Source==PreviewArticleSource.Local?"локального артикула":"текущей продукции ERP")}: {PreviewArticleKey(data)}{PreviewBatch(data)}.";
        if(_bindingProfile is not null)note+=" Привязки изменены для текущего просмотра; производственные профили не изменены.";
        Show(Image(bytes,rendered.Image.Png,rendered.Image.Raster.Width,rendered.Image.Raster.Height,rendered.Dpi,"MXL",[note,..rendered.Image.Warnings]),name);
    }
    private LabelPreviewImage Image(byte[] source,byte[] png,int width,int height,int dpi,string language,string[] warnings)=>
        new(new(Guid.NewGuid(),PreviewMarker,_fileName??"MXL",_data?.Product.Code??"","",0,DateTimeOffset.UtcNow,width,height,dpi,0,language,warnings,LabelIdentity.Hash(source),LabelIdentity.Hash(png)),png);
    private void Error(string message) {
        if(IsDisposed)return;_fileError="Не удалось открыть макет: "+message;_selected=null;_focused.ShowPreview(null,_fileError);_heading.Text="ОШИБКА ПРОСМОТРА";_notes.Text="";UpdateMode();
    }
    private int PrintDpi=>_selected?.Info.Dpi is 203 or 300 or 406?_selected.Info.Dpi:_prnDpi.SelectedIndex switch{1=>203,2=>300,3=>406,_=>0};
    private string PhysicalSize=>_selected is null||PrintDpi==0?"":$"{_selected.Info.Width*25.4/PrintDpi:0.##} × {_selected.Info.Height*25.4/PrintDpi:0.##} мм · {PrintDpi} dpi";
    private void Print() {
        var image=_selected;if(_loading||image is null||PrintDpi==0)return;
        _loading=true;UpdateMode();
        try {
            // Freeze the displayed PNG before opening the modal printer dialog.
            using var frozen=new PreviewPrinting(image,PrintDpi);using var document=frozen.CreateDocument(_heading.Text+(_data is null?"":" · "+_data.Product.Code+" · партия "+_data.Product.Batch)+" · "+PhysicalSize);
            using var dialog=new PrintDialog{Document=document,UseEXDialog=true,AllowSomePages=false,AllowSelection=false,AllowCurrentPage=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(!document.PrinterSettings.IsValid)throw new InvalidOperationException("Выбранный принтер Windows недоступен. Проверьте очередь и установленный драйвер.");
            frozen.ValidatePage(document.DefaultPageSettings);
            document.Print();PrintNotice("Изображение передано в очередь «"+document.PrinterSettings.PrinterName+"». Документ: "+document.DocumentName+". Физическая печать и нанесение не подтверждались.");
        } catch(Exception ex){if(!IsDisposed){PrintNotice("Не удалось отправить изображение в очередь: "+ex.Message);MessageBox.Show(this,ex.Message,"Печать из просмотра не выполнена",MessageBoxButtons.OK,MessageBoxIcon.Error);}}
        finally{if(!IsDisposed){_loading=false;UpdateMode();}}
    }
    private void PrintNotice(string message) {
        _notes.AppendText("\r\n"+message);_notes.Visible=true;PerformLayout();
        _actions.ScrollControlIntoView(_notes);_notes.SelectionStart=_notes.TextLength;_notes.ScrollToCaret();
    }
    public void UpdateSnapshot(UiSnapshot? snapshot,bool online) {
        bool changed=_online!=online;_online=online;
        for(int i=0;i<_gallery.Length;i++) {
            var marker=(MarkerId)i;var unit=marker==MarkerId.Roll?snapshot?.Roll:snapshot?.Pallet;var info=snapshot?.Previews?.SingleOrDefault(p=>p.Marker==marker);
            if(!online||unit is null||info is null||info.UnitSha256!=LabelIdentity.UnitHash(unit))_gallery[i].ShowPreview(null);
            else {var image=_client.CachedPreview(info.JobId);_gallery[i].ShowPreview(image,image is null?"Загрузка сохранённого отпечатка…":null);}
        }
        if(changed)UpdateMode();
    }
    private void UpdateMode() {
        bool focused=_selected is not null||_fileError is not null;
        foreach(var view in _gallery)view.Visible=!focused;
        _focused.Visible=focused;_back.Visible=focused;_notes.Visible=focused&&!string.IsNullOrWhiteSpace(_notes.Text);
        _rotate.Visible=focused;_rotate.Enabled=!_loading&&_selected is not null;
        _bindings.Visible=_editCodes.Visible=_fill.Visible=_source.Visible=_mxl is not null;
        _bindings.Enabled=!_loading&&_mxl is not null;
        _fill.Enabled=!_loading&&_online&&_mxl is not null;_source.Enabled=!_loading&&(_data is not null||_codes.Length>0);_editCodes.Enabled=!_loading&&_mxl is not null;
        _openMxl.Enabled=_openPrn.Enabled=_back.Enabled=!_loading;
        _prnDpi.Visible=_selected is not null&&_selected.Info.Dpi==0;_prnDpi.Enabled=!_loading;
        _print.Enabled=!_loading&&_selected?.Png is not null&&PrintDpi!=0;
        _article.Visible=_mxl is not null||_prnDpi.Visible;
        _article.Text=_mxl is null?(PrintDpi==0?"Укажите исходное разрешение PRN для определения размера печати.":"Печать: "+PhysicalSize):
            _data is null?"Выберите источник данных кнопкой «Заполнить шаблон данными». Размер исходного просмотра: "+PhysicalSize:
            $"{(_data.Source==PreviewArticleSource.Local?"Локально":"ERP")} · {PreviewArticleKey(_data)} · {_data.Product.Name}{PreviewBatch(_data)}";
        if(!focused)_heading.Text="ПРОСМОТР · РУЛОН / ПОДДОН 1 / ПОДДОН 2";
        PerformLayout();
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);if(_gallery is null)return;int w=Width,h=Height;
        int side=Math.Clamp(w/5,280,340),imageWidth=Math.Max(1,w-side-36);
        _actions.SetBounds(w-side-12,12,side,Math.Max(1,h-24));
        _focused.SetBounds(12,12,imageWidth,Math.Max(1,h-24));
        int width=Math.Max(1,(imageWidth-24)/3);
        for(int i=0;i<_gallery.Length;i++)_gallery[i].SetBounds(12+i*(width+12),12,width,Math.Max(1,h-24));
        int y=8,contentWidth=Math.Max(1,_actions.ClientSize.Width-16);
        Point scroll=_actions.AutoScrollPosition;
        void Place(Control control,int height,bool visible=true) {
            if(!visible)return;
            control.SetBounds(8+scroll.X,y+scroll.Y,contentWidth,height);y+=height+8;
        }
        bool focused=_selected is not null||_fileError is not null,prn=_selected is not null&&_selected.Info.Dpi==0,mxl=_mxl is not null;
        Place(_heading,88);Place(_print,56);Place(_rotate,56,focused);Place(_openMxl,56);Place(_openPrn,56);Place(_back,56,focused);
        Place(_bindings,56,mxl);Place(_editCodes,56,mxl);Place(_fill,56,mxl);Place(_source,56,mxl);Place(_prnDpi,42,prn);
        Place(_article,112,mxl||prn);Place(_notes,200,focused&&!string.IsNullOrWhiteSpace(_notes.Text));
        _actions.AutoScrollMinSize=new Size(0,y);
    }
    internal void CheckLayout() {
        PerformLayout();foreach(var control in Controls.Cast<Control>().Where(c=>c.Visible))if(!ClientRectangle.Contains(control.Bounds))throw new InvalidOperationException("Preview control clipped: "+control.GetType().Name);
        var visible=Controls.Cast<Control>().Where(c=>c.Visible).ToArray();
        for(int i=0;i<visible.Length;i++)for(int j=i+1;j<visible.Length;j++)if(visible[i].Bounds.IntersectsWith(visible[j].Bounds))throw new InvalidOperationException("Preview controls overlap: "+visible[i].GetType().Name+" / "+visible[j].GetType().Name);
        var actions=_actions.Controls.Cast<Control>().Where(c=>c.Visible).ToArray();
        for(int i=0;i<actions.Length;i++) {
            var bounds=actions[i].Bounds;bounds.Offset(-_actions.AutoScrollPosition.X,-_actions.AutoScrollPosition.Y);
            if(bounds.Left<0||bounds.Right>_actions.ClientSize.Width||bounds.Top<0||bounds.Bottom>_actions.AutoScrollMinSize.Height)
                throw new InvalidOperationException("Preview sidebar action clipped: "+actions[i].GetType().Name);
            for(int j=i+1;j<actions.Length;j++)if(actions[i].Bounds.IntersectsWith(actions[j].Bounds))throw new InvalidOperationException("Preview sidebar actions overlap.");
        }
        if(_focused.Visible&&(_focused.Top!=12||_focused.Bottom!=Height-12||_focused.Right>_actions.Left-12))throw new InvalidOperationException("Focused preview does not use its full available height.");
    }
    internal async Task CheckArticlePreviewAsync(string? screenshots=null) {
        if(!_client.IsFormTest)return;
        var before=(await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),default)).Snapshot.Product;
        string path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","LabelConvert","Samples","roll-qr.mxl"));
        _mxl=await File.ReadAllBytesAsync(path);_fileName="МАКЕТ ДЛЯ ПРОВЕРКИ";_data=null;await RenderMxlCoreAsync();CheckSidebarSizes();
        string? original=_selected?.Info.PngSha256;
        var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:MarkerId.Roll,ProductCode:"00000002",PreviewSource:PreviewArticleSource.Local),default);
        _data=reply.ArticlePreview??throw new InvalidOperationException("Missing preview chooser data.");await RenderMxlCoreAsync();CheckSidebarSizes();
        using(var bindings=new MxlBindingsForm(_mxl,_data.ProfileJson,_client,MarkerId.Roll,"Проверка привязок",shared:true,data:_data,preview:true)) {
            await bindings.CheckEditorAsync();
            if(screenshots is not null)await bindings.SaveScreenshotsAsync(screenshots);
            _bindingProfile=bindings.ProfileJson;_data=bindings.PreviewData;await RenderMxlCoreAsync();CheckSidebarSizes();
        }
        var profileTest=Directory.CreateTempSubdirectory("PackLabelling-profiles-");
        try {
            await File.WriteAllBytesAsync(Path.Combine(profileTest.FullName,"test.mxl"),_mxl);
            using var profiles=new MxlDataProfilesForm(new PackLabelling.Core.EquipmentOptions{MxlDataProfiles=new(){["Общий"]=new MxlDataProfile().Json()}},[],profileTest.FullName,_client);
            profiles.CheckLayoutSizes();profiles.CheckEditing();
        } finally {profileTest.Delete(recursive:true);}
        var image=_selected??throw new InvalidOperationException("Filled preview missing.");
        if(_data.Product.Code!="00000101"||image.Info.ProductCode!=_data.Product.Code||image.Info.PngSha256==original||!_article.Text.Contains("000101",StringComparison.Ordinal))throw new InvalidOperationException("Choosing preview data did not update its image and product caption.");
        var descriptions=MxlCodePreview.Describe(_mxl,_data);
        using(var editor=new PreviewCodeEditor(descriptions)) {
            foreach(var size in new[]{new Size(760,520),new Size(1200,800)}){editor.ClientSize=size;editor.CheckLayout();}
            editor.CheckGeneration();
        }
        var qr=descriptions.Single(c=>c.Name=="QRкод1") with{Symbology="Qr"};
        _codes=[qr with{Value="invalid"}];await RenderMxlAsync();
        if(_selected is not null||_print.Enabled)throw new InvalidOperationException("Invalid manual code left an old image printable.");
        _codes=[qr with{Value=MxlCodePreview.Generate("Qr")}];await RenderMxlCoreAsync();CheckSidebarSizes();
        image=_selected??throw new InvalidOperationException("Manual code preview missing.");
        if(image.Info.PngSha256==original||!image.Info.Warnings.Any(w=>w.Contains("образцы",StringComparison.Ordinal)))throw new InvalidOperationException("Manual preview was not identified.");
        using(var print=new PreviewPrinting(image,image.Info.Dpi)) {
            if(Math.Abs(print.WidthInches-(float)image.Info.Width/image.Info.Dpi)>0.00001f)throw new InvalidOperationException("Printer used screen dimensions instead of label DPI.");
            using var page=new Bitmap((int)Math.Ceiling(print.WidthInches*100),(int)Math.Ceiling(print.HeightInches*100));page.SetResolution(100,100);
            using(var graphics=Graphics.FromImage(page)){graphics.Clear(Color.White);print.Draw(graphics);}
            bool ink=false;for(int y=0;y<page.Height&&!ink;y++)for(int x=0;x<page.Width&&!ink;x++)ink=page.GetPixel(x,y).R<128;
            if(!ink||LabelIdentity.Hash(image.Png!)!=image.Info.PngSha256)throw new InvalidOperationException("Printing changed the frozen PNG or rendered an empty label.");
        }
        using(var picker=new ArticlePreviewPicker(_client,MarkerId.Roll)) {
            foreach(var size in new[]{new Size(850,550),new Size(1100,650)}){picker.ClientSize=size;picker.CheckLayout();}
            await picker.CheckSourcesAsync();
        }
        if((await _client.SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),default)).Snapshot.Product!=before)throw new InvalidOperationException("Preview selection changed the active product.");
        _selected=null;_mxl=null;_data=null;_fileName=null;_bindingProfile=null;_codes=[];UpdateMode();CheckLayout();
    }
    private void CheckSidebarSizes() {
        var original=Size;
        try {
            foreach(var size in new[]{new Size(1280,620),new Size(1920,850)}) {
                Size=size;_actions.AutoScrollPosition=Point.Empty;CheckLayout();
                _actions.AutoScrollPosition=new Point(0,10000);CheckLayout();
                if(_notes.Visible&&!_actions.ClientRectangle.IntersectsWith(_notes.Bounds))
                    throw new InvalidOperationException("Preview notes cannot be reached by scrolling the sidebar.");
            }
        } finally{_actions.AutoScrollPosition=Point.Empty;Size=original;PerformLayout();}
    }
    protected override void Dispose(bool disposing){if(disposing&&!IsDisposed){_filesStop.Cancel();_filesStop.Dispose();}base.Dispose(disposing);}
}
