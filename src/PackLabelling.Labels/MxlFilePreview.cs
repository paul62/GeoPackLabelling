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
        double aspect=document.WidthQuarterPoints/document.HeightQuarterPoints;
        if(!double.IsFinite(aspect)||aspect<=0)throw new InvalidDataException("Некорректные размеры MXL.");
        profile.WidthMm=aspect>=1?Math.Min(200,100*aspect):100;
        profile.HeightMm=profile.WidthMm/aspect;
        if(profile.HeightMm>500){profile.HeightMm=500;profile.WidthMm=500*aspect;}
        if(profile.WidthMm<10||profile.HeightMm<10)throw new InvalidDataException("Пропорции MXL выходят за пределы предпросмотра.");
        return profile;
    }
}
