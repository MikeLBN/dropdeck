// The smallest app like DropDeck's island process: a layered tool window, a tray icon and a 1 s timer (WinForms, .NET Framework 4.8).
using System;
using System.Drawing;
using System.Windows.Forms;
sealed class F : Form
{
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x8000000; return cp; } }
}
static class P
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        var f = new F();
        var h = f.Handle;
        var ni = new NotifyIcon { Icon = SystemIcons.Application, Visible = true, Text = "bare" };
        var t = new Timer { Interval = 1000 };
        t.Tick += delegate { };
        t.Start();
        Application.Run();
    }
}
