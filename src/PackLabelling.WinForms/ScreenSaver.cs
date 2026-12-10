using System.Globalization;
using System.Runtime.InteropServices;
using Timer = System.Windows.Forms.Timer;

namespace PackLabelling.WinForms;

internal static class ScreenSaver
{
    internal static bool TryRun(string[] args,Func<string> readPipeName,bool formTest,bool standalone=false)
    {
        string command=args.FirstOrDefault()??"/s";
        bool requested=command=="--screensaver";
        if(!standalone&&!requested&&!string.Equals(Path.GetExtension(Environment.ProcessPath),".scr",StringComparison.OrdinalIgnoreCase))
            return false;

        string[] parts=command.Split(':',2);
        switch(requested?"/s":parts[0].ToLowerInvariant())
        {
            case "/s":
                RunFullScreen(readPipeName(),formTest);
                break;
            case "/p":
                string? handle=parts.Length==2?parts[1]:args.ElementAtOrDefault(1);
                if(nint.TryParse(handle,NumberStyles.Integer,CultureInfo.InvariantCulture,out nint parent))
                    RunPreview(parent);
                break;
            case "/c":
                MessageBox.Show("Подключение берётся из настроек PackLabelling.","PackLabelling",MessageBoxButtons.OK,MessageBoxIcon.Information);
                break;
        }
        return true;
    }

    private static void RunFullScreen(string pipe,bool formTest)
    {
        Screen screen=Screen.FromPoint(Cursor.Position);
        using var form=new MainForm(pipe,formTest,screenSaver:true)
        {
            MinimumSize=Size.Empty,
            Bounds=screen.Bounds,
            ShowInTaskbar=false,
            TopMost=true
        };
        var covers=Screen.AllScreens.Where(other=>other.DeviceName!=screen.DeviceName)
            .Select(other=>new Form
            {
                BackColor=Color.Black,Bounds=other.Bounds,StartPosition=FormStartPosition.Manual,
                FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,TopMost=true
            }).ToArray();
        using var movement=new Timer {Interval=100};
        var dismiss=new DismissOnInput(form);
        form.Shown+=(_,_)=>{
            foreach(var cover in covers)cover.Show(form);
            form.Activate();
            Point start=Cursor.Position;
            movement.Tick+=(_,_)=>{
                var now=Cursor.Position;
                if(Math.Abs(now.X-start.X)>=4||Math.Abs(now.Y-start.Y)>=4)form.Close();
            };
            movement.Start();
        };
        Application.AddMessageFilter(dismiss);
        Cursor.Hide();
        try {Application.Run(form);}
        finally {
            movement.Stop();
            Cursor.Show();
            Application.RemoveMessageFilter(dismiss);
            foreach(var cover in covers)cover.Dispose();
        }
    }

    private sealed class DismissOnInput(Form form):IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            if(message.Msg is not (>=0x0100 and <=0x0109 or >=0x0201 and <=0x020E or 0x0246 or 0x0247))
                return false;
            form.Close();
            return true;
        }
    }

    private static void RunPreview(nint parent)
    {
        nint parentDpi=GetWindowDpiAwarenessContext(parent);
        if(parentDpi==0)return;
        nint previousDpi=SetThreadDpiAwarenessContext(parentDpi);
        if(previousDpi==0)return;

        nint preview=0;
        try {
            if(!GetClientRect(parent,out var rect))return;
            const uint child=0x40000000,visible=0x10000000,centerText=0x1,centerVertically=0x200;
            // Create the native child in the target window from the start. WinForms reparenting can fail across DPI modes.
            preview=CreateWindowExW(0,"STATIC","PackLabelling",child|visible|centerText|centerVertically,
                0,0,rect.Right,rect.Bottom,parent,0,0,0);
            if(preview==0)return;
            using var context=new ApplicationContext();
            using var timer=new Timer {Interval=250};
            timer.Tick+=(_,_)=>{
                if(!GetClientRect(parent,out var bounds)||!IsWindow(preview)) {
                    context.ExitThread();
                    return;
                }
                if(bounds.Right!=rect.Right||bounds.Bottom!=rect.Bottom) {
                    const uint noZOrder=0x4,noActivate=0x10;
                    SetWindowPos(preview,0,0,0,bounds.Right,bounds.Bottom,noZOrder|noActivate);
                    rect=bounds;
                }
            };
            timer.Start();
            Application.Run(context);
        } finally {
            if(preview!=0)DestroyWindow(preview);
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint handle,out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint handle);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateWindowExW(uint extendedStyle,string className,string title,uint style,
        int x,int y,int width,int height,nint parent,nint menu,nint instance,nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint handle,nint after,int x,int y,int width,int height,uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint handle);
}
