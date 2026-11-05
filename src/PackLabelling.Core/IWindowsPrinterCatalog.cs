using PackLabelling.Contracts;
namespace PackLabelling.Core;
public interface IWindowsPrinterCatalog {
    Task<WindowsPrinterCatalogView> ReadAsync(CancellationToken ct);
}
