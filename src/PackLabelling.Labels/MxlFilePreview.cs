namespace PackLabelling.Labels;

public static class MxlFilePreview {
    // Preserve parameter names on the unfilled layout. Never substitute production data.
    public static LabelConversion Render(byte[] bytes,CancellationToken ct=default) {
        var document=MxlDocument.Load(bytes);
        var profile=ProfileFor(document);
        string[] fields=profile.RequiredFields(document).ToArray();
        var values=fields.Select((name,i)=>(name,value:"["+(i+1)+"]")).ToDictionary(x=>x.name,x=>x.value,StringComparer.Ordinal);
        var result=new MxlConverter().Convert(document,profile,values,ct,previewOnly:true);
        return result with{Warnings=result.Warnings.Concat(fields.Select((name,i)=>"["+(i+1)+"] — "+name)).ToArray()};
    }
    internal static LabelProfile ProfileFor(MxlDocument document) {
        var profile=new LabelProfile {WidthMm=100,HeightMm=75,Dpi=203,Language="WindowsDriver",AllowFontSubstitution=true,MarginMm=1};
        // A source preview may be printed. Its physical size must come from
        // MXL's 1/288-inch units; fitting the window belongs to the UI only.
        profile.WidthMm=document.WidthQuarterPoints*25.4/288+2*profile.MarginMm;
        profile.HeightMm=document.HeightQuarterPoints*25.4/288+2*profile.MarginMm;
        if(!double.IsFinite(profile.WidthMm)||!double.IsFinite(profile.HeightMm)||
            profile.WidthMm is <10 or >500||profile.HeightMm is <10 or >500)
            throw new InvalidDataException("Исходный размер MXL с полями выходит за диапазон 10..500 мм.");
        return profile;
    }
}
