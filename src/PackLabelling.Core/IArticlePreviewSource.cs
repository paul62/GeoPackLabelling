using PackLabelling.Contracts;
namespace PackLabelling.Core;
public interface IArticlePreviewSource {
    Task<LabelPreviewImage?> ReadSelectedTemplateAsync(MarkerId marker,ProductData product,CancellationToken ct)=>Task.FromResult<LabelPreviewImage?>(null);
    Task<ArticlePreviewData> ReadAsync(MarkerId marker,string? code,PreviewArticleSource source,CancellationToken ct,string? previewTemplate=null,string? ekn=null);
}
