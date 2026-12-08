using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DropDeck
{
    /// <summary>A note on the shelf.</summary>
    public sealed class Note
    {
        public string text = "";
        public DateTime at = DateTime.Now;
    }

    /// <summary>The note shelf: %APPDATA%\DropDeck\notes.json, newest first.</summary>
    static class NoteStore
    {
        public static string FilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "notes.json"); }
        }

        public static List<Note> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var l = new JavaScriptSerializer().Deserialize<List<Note>>(File.ReadAllText(FilePath));
                    if (l != null) { l.RemoveAll(n => n == null); return l; }
                }
            }
            catch (Exception ex) { Program.Log(new Exception("Notes: " + ex.Message, ex)); }
            return new List<Note>();
        }

        public static void Save(List<Note> l)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(l));
            }
            catch (Exception ex) { Program.Log(new Exception("Notes: " + ex.Message, ex)); }
        }
    }

    /// <summary>
    /// Editing a note: a borderless text box laid over the note's row in the island (the island itself is a layered
    /// window and can't hold a text box). Enter = new line, Ctrl+Enter or clicking away = save, Esc = cancel.
    /// </summary>
    sealed class NoteEditor : Form
    {
        readonly TextBox box;
        readonly Action<string> done;
        bool finished;

        public NoteEditor(Rectangle screenRect, string text, string fontFamily, float scale, Action<string> onDone)
        {
            done = onDone;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(44, 44, 46);
            int pad = (int)(10 * scale);
            Bounds = new Rectangle(screenRect.X, screenRect.Y, screenRect.Width, Math.Max(screenRect.Height, (int)(110 * scale)));
            Padding = new Padding(pad);
            Font f;
            try { f = new Font(string.IsNullOrWhiteSpace(fontFamily) ? "Segoe UI" : fontFamily, 14f * scale, GraphicsUnit.Pixel); }
            catch { f = new Font("Segoe UI", 14f * scale, GraphicsUnit.Pixel); }
            box = new TextBox
            {
                Multiline = true, AcceptsReturn = true, AcceptsTab = false, BorderStyle = BorderStyle.None, WordWrap = true,
                ScrollBars = ScrollBars.None, BackColor = BackColor, ForeColor = Color.FromArgb(242, 242, 247), Font = f,
                Dock = DockStyle.Fill, Text = (text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            Controls.Add(box);
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Finish(false); }
                else if (e.KeyCode == Keys.Enter && e.Control) { e.SuppressKeyPress = true; Finish(true); }
                else if (e.KeyCode == Keys.A && e.Control) { e.SuppressKeyPress = true; box.SelectAll(); }
            };
            Deactivate += delegate { Finish(true); };
            Shown += delegate { Activate(); box.Focus(); box.SelectionStart = box.TextLength; };
            Region = Rounded(ClientRectangle, (int)(14 * scale));
            Resize += delegate { Region = Rounded(ClientRectangle, (int)(14 * scale)); };
        }

        static Region Rounded(Rectangle r, int rad)
        {
            using (var p = new GraphicsPath())
            {
                int d = rad * 2;
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                return new Region(p);
            }
        }

        void Finish(bool save)
        {
            if (finished) return;
            finished = true;
            string t = save ? box.Text.Replace("\r\n", "\n").TrimEnd() : null;
            BeginInvoke((MethodInvoker)delegate { Close(); done(t); });
        }
    }
}
