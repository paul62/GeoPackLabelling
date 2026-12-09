using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.WinForms;

internal sealed partial class LayoutsPage : UserControl {
    private readonly string _serviceDirectory=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Service"));
    private EquipmentClient _client=null!;
    private CancellationToken _stop;
    private Func<string?> _currentEkn=null!;
    private bool _loading,_populated;
    private string? _shownEkn;

    public LayoutsPage()=>InitializeComponent();

    internal void Connect(EquipmentClient client,CancellationToken stop,Func<string?> currentEkn) {
        _client=client;_stop=stop;_currentEkn=currentEkn;
        _roll.Connect(client,stop,MarkerId.Roll,"РУЛОН");
        _pallet.Connect(client,stop,MarkerId.PalletSide1,"ПОДДОН");
        _articles.SelectionChangeCommitted+=async(_,_)=>await ShowPairAsync();
    }

    internal async Task ActivateAsync() {
        if(_loading||IsDisposed)return;
        if(!_populated) {
            _loading=true;
            _articles.Enabled=false;
            try {
                var articles=new List<ArticleChoice>();
                await foreach(var choice in ArticleChoice.ReadLocalAsync(_client,_stop))articles.Add(choice);
                if(IsDisposed)return;
                string? currentEkn=_currentEkn();
                _articles.Items.AddRange(articles.Cast<object>().ToArray());
                _articles.SelectedItem=articles.FirstOrDefault(choice=>choice.Ekn==currentEkn)??articles.FirstOrDefault();
                _status.Text=articles.Count==0?"Нет артикулов.":"";
                _populated=articles.Count>0;
            } catch(OperationCanceledException) when(_stop.IsCancellationRequested) {return;}
            catch(Exception ex){if(!IsDisposed)_status.Text=ex.Message;return;}
            finally {_loading=false;if(!IsDisposed)_articles.Enabled=true;}
        }
        if(!_roll.Dirty&&!_pallet.Dirty)_shownEkn=null;
        await ShowPairAsync();
    }

    internal async Task OpenArticleAsync(string ekn) {
        await ActivateAsync();
        if(IsDisposed)return;
        var choice=_articles.Items.OfType<ArticleChoice>().FirstOrDefault(item=>item.Ekn==ekn);
        if(choice is null)return;
        _articles.SelectedItem=choice;
        await ShowPairAsync();
    }

    internal void CheckLayout() {
        LayoutAudit.Check(_layout);
        _roll.CheckLayout();
        _pallet.CheckLayout();
    }

    private async Task ShowPairAsync() {
        if(_loading||IsDisposed||_articles.SelectedItem is not ArticleChoice {Ekn:{} ekn}||ekn==_shownEkn)return;
        if((_roll.Dirty||_pallet.Dirty)&&MessageBox.Show(this,"Отменить несохранённые привязки?","Смена артикула",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) {
            _articles.SelectedItem=_articles.Items.OfType<ArticleChoice>().FirstOrDefault(item=>item.Ekn==_shownEkn);
            return;
        }
        _articles.Enabled=false;_loading=true;
        try {
            var options=WindowsRegistrySettings.ReadPublic()?.Application??new EquipmentOptions();
            await Task.WhenAll(LoadAsync(_roll,MarkerId.Roll),LoadAsync(_pallet,MarkerId.PalletSide1));
            _shownEkn=ekn;
            async Task LoadAsync(LayoutBindingsCard card,MarkerId marker) {
                try {
                    var reply=await _client.SendAsync(new(Guid.NewGuid(),CommandKind.ReadArticlePreview,Marker:marker,ProductEkn:ekn),_stop);
                    if(!reply.Accepted||reply.ArticlePreview is not {TemplateFile:{Length:>0} file} data)
                        throw new InvalidDataException(reply.Accepted?"Макет не назначен.":reply.Message);
                    string path=ArticleTemplateCatalog.Inside(options,_serviceDirectory,file);
                    if(new FileInfo(path).Length is <1 or >5*1024*1024)throw new InvalidDataException("Недопустимый размер MXL.");
                    var bytes=await File.ReadAllBytesAsync(path,_stop);
                    if(!IsDisposed)await card.LoadAsync(data,bytes,options,_serviceDirectory);
                } catch(OperationCanceledException) when(_stop.IsCancellationRequested) { }
                catch(Exception ex){if(!IsDisposed)card.Unavailable(ex.Message);}
            }
        } catch(Exception ex) when(!_stop.IsCancellationRequested) {
            if(!IsDisposed)_status.Text=ex.Message;
        } finally {_loading=false;if(!IsDisposed)_articles.Enabled=true;}
    }
}
