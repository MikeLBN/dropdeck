// A stand-in for a small program that DropDeck can control: "on", "off", "state" (exit code 0 on, 1 off), "flip" (as from its own tray icon).
using System; using System.IO; using System.Runtime.InteropServices;
static class Lamp {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  static int Main(string[] a) {
    string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lamp.txt"), v = File.Exists(f) ? File.ReadAllText(f) : "off", c = a.Length > 0 ? a[0] : "state";
    if (c == "state") return v == "on" ? 0 : 1;
    File.WriteAllText(f, c == "flip" ? (v == "on" ? "off" : "on") : c);
    PostMessage((IntPtr)0xFFFF, RegisterWindowMessage("DropDeck.Toggles"), IntPtr.Zero, IntPtr.Zero);
    return 0;
  }
}
