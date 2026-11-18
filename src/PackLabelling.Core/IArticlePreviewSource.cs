using PackLabelling.Contracts;
namespace PackLabelling.Core;
public interface IArticlePreviewSource {
    Task<ArticlePreviewData> ReadAsync(MarkerId marker,string? code,PreviewArticleSource source,CancellationToken ct,string? previewTemplate=null,string? ekn=null);
}
