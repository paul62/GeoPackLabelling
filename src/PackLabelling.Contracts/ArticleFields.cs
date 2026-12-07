namespace PackLabelling.Contracts;

public sealed record ArticleField(string Name,string Caption,string Type,int Length=0,bool Required=false);
public sealed record ArticleTemplateSelection(string? RollMxl=null,string? PalletMxl=null,
    string? RollProfile=null,string? PalletProfile=null,string? AutoRollMxl=null,string? AutoPalletMxl=null,
    string? AutoRollProfile=null,string? AutoPalletProfile=null) {
    public (string? Template,string? Profile) For(MarkerId marker,bool local) =>
        (marker==MarkerId.Roll,local) switch {
            (true,true)=>(RollMxl,RollProfile), (false,true)=>(PalletMxl,PalletProfile),
            (true,false)=>(AutoRollMxl,AutoRollProfile), _=>(AutoPalletMxl,AutoPalletProfile)
        };
}
public sealed record ArticleTemplateChoices(string[] Roll,string[] Pallet,string[]? Profiles=null);
public sealed record ManualArticleDraft(Dictionary<string,string?> Fields,ArticleTemplateSelection? Templates=null);
public sealed record ArticleEditView(string ProductCode,string Version,Dictionary<string,string?> Fields,ArticleTemplateSelection? Templates=null);
public static class ArticleFields {
    public const int EknMaxLength=8;
    public const string ManualOriginKey="__packlabelling_manual";
    public static readonly ArticleField[] All=[
        new("ProductEKN","EKN","text",EknMaxLength,true),new("ProductCategory","Наименование или категория","text",100,true),
        new("ProductMark","Марка","text",100),new("ProductType","Тип продукции","text",100),
        new("LabelTemplate","Макет рулона из 1С","text",100),new("PalletLabelTemplate","Макет поддона из 1С","text",100),
        new("QREnabled","QR включён 0 или 1","bool"),
        new("QRErrorCorrection","Защита QR: L, M, Q или H","text",1),
        new("QRSiteAddress","Адрес сайта для QR","text",15),new("QRManufacturer","Производитель для QR","text",2),
        new("EANCodeSingle","EAN одиночной упаковки","ean",13),new("EANCodeGroup","EAN групповой упаковки","ean",13),
        new("SinglePackQuantity","Количество в одиночной упаковке","int"),new("GroupPackQuantity","Количество в групповой упаковке","int"),
        new("Standart","Нормативный документ","text",100),
        new("StandartNotify","Примечание к нормативному документу","text",100),new("RollDimensions","Размеры рулона","text",20),
        new("ProductMaterial","Материал","text",250),new("Mass1sqm","Масса одного квадратного метра","text",5),
        new("PalletNotify","Примечание для поддона","text",250),new("ProductCategoryEN","Наименование на английском","text",100),
        new("ProductMarkEN","Марка на английском","text",100),new("ProductTypeEN","Тип на английском","text",50),
        new("StandartEN","Нормативный документ на английском","text",100),new("StandartNotifyEN","Примечание к документу на английском","text",100),
        new("ProductMaterialEN","Материал на английском","text",250),new("PalletNotifyEN","Примечание для поддона на английском","text",250),
        new("ExpDate","Срок годности","text",15),new("ExpDateEN","Срок годности на английском","text",150)
    ];
}
