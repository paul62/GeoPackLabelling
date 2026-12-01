using System.Runtime.CompilerServices;
using PackLabelling.Contracts;

namespace PackLabelling.WinForms;

internal sealed record ArticleChoice(string? Ekn,string Name,PreviewArticleSource Source) {
    public override string ToString() {
        string article=string.IsNullOrEmpty(Name)?Ekn??"":$"{Ekn} · {Name}";
        return Source==PreviewArticleSource.Local?article:Ekn is null?"1С · Текущая продукция":"1С · "+article;
    }

    internal static async IAsyncEnumerable<ArticleChoice> ReadLocalAsync(EquipmentClient client,
        [EnumeratorCancellation] CancellationToken ct) {
        int offset=0;
        while(true) {
            var reply=await client.SendAsync(new(Guid.NewGuid(),CommandKind.ListLocalArticles,Offset:offset,PageSize:100),ct);
            if(!reply.Accepted||reply.Articles is not {} page)throw new InvalidDataException(reply.Message);
            int eknColumn=Array.IndexOf(page.Columns,"ProductEKN");
            int[] nameColumns=Array.ConvertAll(new[]{"ProductCategory","ProductMark","ProductType"},name=>Array.IndexOf(page.Columns,name));
            foreach(var row in page.Rows) {
                if(eknColumn<0||eknColumn>=row.Length||row[eknColumn]?.Trim() is not {Length:>0} ekn)continue;
                string name=string.Join(" ",nameColumns.Where(i=>i>=0&&i<row.Length).Select(i=>row[i]).Where(s=>!string.IsNullOrWhiteSpace(s)));
                yield return new(ekn,name,PreviewArticleSource.Local);
            }
            offset+=page.Rows.Length;
            if(offset>=page.Total||page.Rows.Length==0)yield break;
        }
    }
}
