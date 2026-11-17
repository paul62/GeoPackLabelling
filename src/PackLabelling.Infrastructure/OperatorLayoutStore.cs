using System.Text.Json;
using PackLabelling.Contracts;
namespace PackLabelling.Infrastructure;

public sealed class OperatorLayoutStore(string path) {
    public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PackLabelling","Interface.json");
    public static MarkerId[] DefaultOrder=>[MarkerId.Roll,MarkerId.PalletSide1,MarkerId.PalletSide2];
    public static bool Valid(IReadOnlyCollection<MarkerId>? order)=>order is {Count:3}&&order.Distinct().Count()==3&&order.All(id=>Enum.IsDefined(id));
    public MarkerId[] Read(){try{var order=JsonSerializer.Deserialize<MarkerId[]>(File.ReadAllText(path));return Valid(order)?order!:DefaultOrder;}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return DefaultOrder;}}
    public void Save(IReadOnlyCollection<MarkerId> order) {
        if(!Valid(order))throw new InvalidDataException("Порядок должен содержать каждый аппликатор один раз.");
        string target=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(target)!);string temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temporary,JsonSerializer.Serialize(order));File.Move(temporary,target,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}
