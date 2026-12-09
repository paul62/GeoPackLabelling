using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.WinForms;

internal sealed partial class AddBatchForm : Form
{

    internal BatchRegistration? Registration {get;private set;}

    public AddBatchForm() => InitializeComponent();

    internal AddBatchForm(EquipmentClient client, CancellationToken stop, ProductData? current, string? selectedEkn) : this()
    {
        _article.SelectedIndexChanged+=(_,_)=>{
            var choice=_article.SelectedItem as ArticleChoice;
            _save.Enabled=choice is not null;
            var batch=choice?.Source==PreviewArticleSource.ErpCurrent?current:null;
            _number.Value=int.TryParse(batch?.Batch,out int initial)&&initial>0?initial:1;
            var batchDate=batch?.BatchDate.ToDateTime(TimeOnly.MinValue);
            _date.Value=batchDate is {} value&&value>=_date.MinDate&&value<=_date.MaxDate?value:DateTime.Today;
        };
        Shown+=async(_,_)=>{
            try {
                await LoadArticlesAsync(_article, client, stop, current, selectedEkn);
                if(IsDisposed)return;
                _article.Enabled=_article.Items.Count>0;
                _status.Text=_article.Enabled?"":"Нет доступных артикулов.";
            } catch(OperationCanceledException) when(stop.IsCancellationRequested){}
              catch(Exception ex){if(!IsDisposed){_status.ForeColor=Theme.Red;_status.Text=ex.Message;}}
        };
        _save.Click+=async(_,_)=>{
            if(_article.SelectedItem is not ArticleChoice {Ekn:{} ekn})return;
            _article.Enabled=_save.Enabled=_cancel.Enabled=false;
            try {
                var reply=await client.SendAsync(new(Guid.NewGuid(),CommandKind.AddLocalBatch,ProductEkn:ekn,
                    BatchNumber:_number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),BatchDate:DateOnly.FromDateTime(_date.Value)),stop);
                if(IsDisposed)return;
                if(!reply.Accepted)throw new InvalidDataException(reply.Message);
                Registration=reply.RegisteredBatch;
                DialogResult=DialogResult.OK;
            } catch(OperationCanceledException) when(stop.IsCancellationRequested){}
              catch(Exception ex){if(!IsDisposed){_status.ForeColor=Theme.Red;_status.Text=ex.Message;}}
            finally {if(!IsDisposed)_article.Enabled=_save.Enabled=_cancel.Enabled=true;}
        };
    }

    internal static async Task LoadArticlesAsync(ComboBox list, EquipmentClient client, CancellationToken stop, ProductData? current, string? selectedEkn) {
        var choices=new Dictionary<string,ArticleChoice>(StringComparer.Ordinal);
        if(current is not null&&ArticleProductionRepository.ValidEkn(current.Code))
            choices.Add(current.Code,new(current.Code,current.Name,PreviewArticleSource.ErpCurrent));
        await foreach(var choice in ArticleChoice.ReadLocalAsync(client,stop)) {
            if(list.IsDisposed)return;
            if(choice.Ekn is {} ekn&&ArticleProductionRepository.ValidEkn(ekn))choices.TryAdd(ekn,choice);
        }
        if(list.IsDisposed)return;
        list.Items.AddRange(choices.Values.OrderBy(c=>c.Ekn,StringComparer.Ordinal).ToArray());
        list.SelectedItem=choices.GetValueOrDefault(current?.Code??"")??choices.GetValueOrDefault(selectedEkn??"");
    }

}
