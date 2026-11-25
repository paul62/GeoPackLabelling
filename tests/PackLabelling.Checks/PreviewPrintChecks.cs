using System.Drawing;
using PackLabelling.Labels;

internal static class PreviewPrintChecks {
    public static Task HardwareMarginsAndWrongMedia() {
        if(PreviewPrintGeometry.MediaMatches(101.6,75,96,75)||!PreviewPrintGeometry.MediaMatches(101.6,75,98,75))
            throw new Exception("The 5 percent media tolerance was not applied independently of the printable area.");
        // Four-inch page, with the label's blank margin extending into the
        // driver's hardware margin. The actual printed content still fits.
        PreviewPrintGeometry.Validate(new(4,3),new(.1f,.1f,3.8f,2.8f),new(0,0,400,300),new(5,5,390,290));
        foreach(var sample in new[]{
            (Ink:new RectangleF(0,0,4,3),Page:new RectangleF(0,0,400,300),Printable:new RectangleF(5,5,390,290)),
            (Ink:new RectangleF(.1f,.1f,3.8f,2.8f),Page:new RectangleF(0,0,300,400),Printable:new RectangleF(0,0,300,400))}) {
            bool rejected=false;
            try{PreviewPrintGeometry.Validate(new(4,3),sample.Ink,sample.Page,sample.Printable);}
            catch(InvalidOperationException ex){rejected=ex.Message.Contains("драйвера",StringComparison.Ordinal);}
            if(!rejected)throw new Exception("Clipped content or wrong paper orientation was accepted.");
        }
        return Task.CompletedTask;
    }
}
