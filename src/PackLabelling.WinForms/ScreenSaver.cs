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
                if(nint.TryParse(handle,NumberStyles.None,CultureInfo.InvariantCulture,out nint parent)&&IsWindow(parent))
                {
                    using var preview=new PreviewWindow(parent);
                    Application.Run(preview);
                }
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

    private sealed class PreviewWindow:Form
    {
        private readonly nint _parent;
        private readonly Timer _boundsTimer=new(){Interval=250};

        public PreviewWindow(nint parent)
        {
            _parent=parent;
            TopLevel=false;
            ShowInTaskbar=false;
            FormBorderStyle=FormBorderStyle.None;
            BackColor=Theme.Ink;
            Controls.Add(new Label {
                Text="PackLabelling", ForeColor=Color.White, Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleCenter
            });
            ResizeToParent();
            _boundsTimer.Tick+=(_,_)=>{if(!ResizeToParent())Close();};
            Shown+=(_,_)=>_boundsTimer.Start();
        }

        protected override CreateParams CreateParams {
            get {
                var parameters=base.CreateParams;
                parameters.Parent=_parent;
                return parameters;
            }
        }

        private bool ResizeToParent()
        {
            if(!GetClientRect(_parent,out var rect))return false;
            Bounds=Rectangle.FromLTRB(0,0,rect.Right,rect.Bottom);
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)_boundsTimer.Dispose();
            base.Dispose(disposing);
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
}
