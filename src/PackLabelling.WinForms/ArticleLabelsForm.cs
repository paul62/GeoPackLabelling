using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
using PackLabelling.Labels;

namespace PackLabelling.WinForms;

internal sealed partial class ArticleLabelsForm : Form {
    private readonly CancellationTokenSource _stop=new();
    private bool _printing;

    public ArticleLabelsForm()=>InitializeComponent();

    internal ArticleLabelsForm(EquipmentClient client,string articleCode) : this() {
        Text="Предпросмотр этикеток · "+articleCode;
        Shown+=async(_,_)=>{
            await Task.WhenAll(
                LoadLabelAsync(client,articleCode,MarkerId.Roll,_roll,_printRoll),
                LoadLabelAsync(client,articleCode,MarkerId.PalletSide1,_pallet,_printPallet));
        };
        _printRoll.Click+=async(_,_)=>await PrintAsync(client,_roll);
        _printPallet.Click+=async(_,_)=>await PrintAsync(client,_pallet);
        FormClosed+=(_,_)=>_stop.Cancel();
        Disposed+=(_,_)=>{_stop.Cancel();_stop.Dispose();};
    }

    private async Task LoadLabelAsync(EquipmentClient client,string code,MarkerId marker,LabelPreview view,Button print) {
        var ct=_stop.Token;
        view.ShowPreview(null,"Загрузка…");
        try {
            var reply=await client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,ProductCode:code,Marker:marker),ct);
            if(!reply.Accepted||reply.ArticlePreview is not {} data)throw new InvalidDataException(reply.Message);
            if(string.IsNullOrWhiteSpace(data.TemplateFile))throw new InvalidDataException("Макет не назначен.");
            var options=WindowsRegistrySettings.ReadPublic()?.Application??new EquipmentOptions();
            string serviceDir=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service"));
            string file=ArticleTemplateCatalog.Inside(options,serviceDir,data.TemplateFile);
            if(new FileInfo(file).Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
            var bytes=await File.ReadAllBytesAsync(file,ct);
            var settings=MxlProfileFiles.ReadForTemplate(options,TemplateStorage.Resolve(options,serviceDir),data.TemplateFile);
            var format=settings is null?MxlDataProfiles.WindowsMedia(options,data.TemplateFile):settings.WindowsMedia;
            var result=await Task.Run(()=>ArticleMxlPreview.Render(bytes,data,ct,blankMissing:true),ct);
            if(IsDisposed||ct.IsCancellationRequested)return;
            var image=result.Image;
            view.ShowPreview(new(new(Guid.NewGuid(),marker,data.TemplateFile,data.Product.Code,"",0,DateTimeOffset.UtcNow,
                image.Raster.Width,image.Raster.Height,result.Dpi,result.Rotation,"MXL",[],"",LabelIdentity.Hash(image.Png),WindowsMedia:format),image.Png));
            print.Enabled=!_printing;
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed)view.ShowPreview(null,ex.Message);}
    }

    private async Task PrintAsync(EquipmentClient client,LabelPreview view) {
        if(_printing||view.Preview is not {} label)return;
        _printing=true;_printRoll.Enabled=_printPallet.Enabled=false;
        try {
            var error=await ConfiguredPreviewPrinting.PrintAsync(this,client,label,label.Info.Dpi,_stop.Token);
            if(!IsDisposed) {
                var heading=view==_roll?_rollTitle:_palletTitle;
                heading.Text=error??(view==_roll?"РУЛОН":"ПОДДОН");
                heading.ForeColor=error is null?Theme.Ink:Theme.Red;
            }
        }
        finally {
            _printing=false;
            if(!IsDisposed){_printRoll.Enabled=_roll.Preview is not null;_printPallet.Enabled=_pallet.Preview is not null;}
        }
    }
}
