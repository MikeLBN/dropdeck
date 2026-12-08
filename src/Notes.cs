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
    /// Notes keep their formatting as light Markdown: **bold**, *italic*, ~~strike~~, and "# " / "## " headings.
    /// (A marker only counts next to text — "5 * 3" stays as typed.)
    /// </summary>
    static class NoteFormat
    {
        public sealed class Run { public string Text = ""; public bool B, I, S; }
        public sealed class Line
        {
            public int Heading;
            public List<Run> Runs = new List<Run>();
            public string Plain { get { var sb = new System.Text.StringBuilder(); foreach (var r in Runs) sb.Append(r.Text); return sb.ToString(); } }
        }

        public static List<Line> Parse(string md)
        {
            var lines = new List<Line>();
            foreach (var raw in (md ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var ln = new Line();
                string t = raw;
                if (t.StartsWith("## ")) { ln.Heading = 2; t = t.Substring(3); }
                else if (t.StartsWith("# ")) { ln.Heading = 1; t = t.Substring(2); }
                bool b = false, it = false, st = false;
                var cur = new System.Text.StringBuilder();
                Action flush = () => { if (cur.Length > 0) { ln.Runs.Add(new Run { Text = cur.ToString(), B = b, I = it, S = st }); cur.Clear(); } };
                for (int i = 0; i < t.Length; )
                {
                    Func<string, bool, bool> marker = (m, on) =>
                    {
                        if (string.CompareOrdinal(t, i, m, 0, m.Length) != 0) return false;
                        if (!on) return i + m.Length < t.Length && !char.IsWhiteSpace(t[i + m.Length]);   // opening: text follows
                        return i > 0 && !char.IsWhiteSpace(t[i - 1]);                                     // closing: text before
                    };
                    if (marker("**", b)) { flush(); b = !b; i += 2; continue; }
                    if (marker("~~", st)) { flush(); st = !st; i += 2; continue; }
                    if (t[i] == '*' && marker("*", it)) { flush(); it = !it; i += 1; continue; }
                    cur.Append(t[i]); i++;
                }
                flush();
                lines.Add(ln);
            }
            return lines;
        }

        public static string Plain(string md)
        {
            var l = Parse(md);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < l.Count; i++) { if (i > 0) sb.Append('\n'); sb.Append(l[i].Plain); }
            return sb.ToString();
        }

        public static string Write(List<Line> lines)
        {
            var sb = new System.Text.StringBuilder();
            for (int li = 0; li < lines.Count; li++)
            {
                var ln = lines[li];
                if (li > 0) sb.Append('\n');
                if (ln.Heading == 1) sb.Append("# "); else if (ln.Heading == 2) sb.Append("## ");
                bool b = false, it = false, st = false;
                foreach (var r in ln.Runs)
                {
                    if (r.Text.Length == 0) continue;
                    bool rb = r.B && ln.Heading == 0;   // headings are bold anyway
                    // markers hug the text: spaces at the edges stay outside them
                    string core = r.Text.Trim(), lead = r.Text.Substring(0, r.Text.Length - r.Text.TrimStart().Length), trail = r.Text.Substring(r.Text.TrimEnd().Length);
                    if (core.Length == 0) { if (st) { sb.Append("~~"); st = false; } if (it) { sb.Append("*"); it = false; } if (b) { sb.Append("**"); b = false; } sb.Append(r.Text); continue; }
                    if (st && !r.S) { sb.Append("~~"); st = false; }
                    if (it && !r.I) { sb.Append("*"); it = false; }
                    if (b && !rb) { sb.Append("**"); b = false; }
                    sb.Append(lead);
                    if (rb && !b) { sb.Append("**"); b = true; }
                    if (r.I && !it) { sb.Append("*"); it = true; }
                    if (r.S && !st) { sb.Append("~~"); st = true; }
                    sb.Append(core);
                    if (trail.Length > 0) { if (st) { sb.Append("~~"); st = false; } if (it) { sb.Append("*"); it = false; } if (b) { sb.Append("**"); b = false; } sb.Append(trail); }
                }
                if (st) sb.Append("~~");
                if (it) sb.Append("*");
                if (b) sb.Append("**");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Editing a note: a borderless rich text box laid over the note's row in the island (the island itself is a layered
    /// window and can't hold one). Select text for the format bar (bold, italic, strikethrough, H1, H2); Ctrl+B / I,
    /// Ctrl+Shift+X, Ctrl+1 / 2 do the same. Enter = new line, Ctrl+Enter or clicking away = save, Esc = cancel.
    /// </summary>
    sealed class NoteEditor : Form
    {
        readonly RichTextBox box;
        readonly Panel bar;
        readonly Action<string> done;
        readonly Font baseFont;
        readonly float scale;
        bool finished, loading;
        static readonly string[] BarKeys = { "B", "I", "S", "H1", "H2" };
        readonly List<Label> barButtons = new List<Label>();

        public NoteEditor(Rectangle screenRect, string text, string fontFamily, float scale, Action<string> onDone)
        {
            done = onDone;
            this.scale = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(44, 44, 46);
            int pad = (int)(10 * scale);
            Bounds = new Rectangle(screenRect.X, screenRect.Y, screenRect.Width, Math.Max(screenRect.Height, (int)(120 * scale)));
            Padding = new Padding(pad);
            try { baseFont = new Font(string.IsNullOrWhiteSpace(fontFamily) ? "Segoe UI" : fontFamily, 14f * scale, GraphicsUnit.Pixel); }
            catch { baseFont = new Font("Segoe UI", 14f * scale, GraphicsUnit.Pixel); }
            box = new RichTextBox
            {
                BorderStyle = BorderStyle.None, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical, WordWrap = true,
                BackColor = BackColor, ForeColor = Color.FromArgb(242, 242, 247), Font = baseFont, Dock = DockStyle.Fill, AcceptsTab = false
            };
            bar = new Panel { Visible = false, BackColor = Color.FromArgb(72, 72, 74), Height = (int)(30 * scale) };
            int bx = (int)(3 * scale);
            foreach (var k in BarKeys)
            {
                var b = new Label
                {
                    Text = k == "S" ? "S" : k, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, BackColor = bar.BackColor,
                    Width = (int)((k.Length > 1 ? 34 : 28) * scale), Height = (int)(24 * scale), Location = new Point(bx, (int)(3 * scale)), Cursor = Cursors.Hand,
                    Font = new Font(baseFont.FontFamily, 13f * scale, k == "B" ? FontStyle.Bold : k == "I" ? FontStyle.Italic : k == "S" ? FontStyle.Strikeout : FontStyle.Bold, GraphicsUnit.Pixel),
                    Tag = k
                };
                b.MouseDown += (s, e) => Apply((string)((Label)s).Tag);   // MouseDown: the selection is still there
                barButtons.Add(b);
                bar.Controls.Add(b);
                bx += b.Width + (int)(2 * scale);
            }
            bar.Width = bx + (int)(1 * scale);
            bar.Region = Rounded(new Rectangle(0, 0, bar.Width, bar.Height), (int)(8 * scale));
            Controls.Add(bar);
            Controls.Add(box);
            bar.BringToFront();
            LoadNote(text);
            box.SelectionChanged += delegate { if (!loading) ShowBar(); };
            box.ContentsResized += (s, e) =>
            {
                // grow with the text (up to a point; then it scrolls)
                int want = Math.Max((int)(120 * scale), e.NewRectangle.Height + Padding.Vertical + (int)(4 * scale));
                Height = Math.Min(want, (int)(420 * scale));
            };
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Finish(false); }
                else if (e.KeyCode == Keys.Enter && e.Control) { e.SuppressKeyPress = true; Finish(true); }
                else if (e.Control && e.KeyCode == Keys.B) { e.SuppressKeyPress = true; Apply("B"); }
                else if (e.Control && e.KeyCode == Keys.I) { e.SuppressKeyPress = true; Apply("I"); }
                else if (e.Control && e.Shift && e.KeyCode == Keys.X) { e.SuppressKeyPress = true; Apply("S"); }
                else if (e.Control && e.KeyCode == Keys.D1) { e.SuppressKeyPress = true; Apply("H1"); }
                else if (e.Control && e.KeyCode == Keys.D2) { e.SuppressKeyPress = true; Apply("H2"); }
                else if ((e.Control && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
                {
                    // paste as plain text (formatting from other apps doesn't fit notes)
                    e.SuppressKeyPress = true;
                    try { if (Clipboard.ContainsText()) box.SelectedText = Clipboard.GetText().Replace("\r\n", "\n"); } catch { }
                }
            };
            Deactivate += delegate { Finish(true); };
            Shown += delegate { Activate(); box.Focus(); box.SelectionStart = box.TextLength; };
            Region = Rounded(ClientRectangle, (int)(14 * scale));
            Resize += delegate { Region = Rounded(ClientRectangle, (int)(14 * scale)); };
        }

        Font FontFor(int heading, bool b, bool i, bool s)
        {
            var st = FontStyle.Regular;
            if (b || heading > 0) st |= FontStyle.Bold;
            if (i) st |= FontStyle.Italic;
            if (s) st |= FontStyle.Strikeout;
            float size = baseFont.Size * (heading == 1 ? 1.45f : heading == 2 ? 1.2f : 1f);
            return new Font(baseFont.FontFamily, size, st, GraphicsUnit.Pixel);
        }

        int HeadingOf(Font f)
        {
            if (f == null) return 0;
            return f.Size > baseFont.Size * 1.32f ? 1 : f.Size > baseFont.Size * 1.1f ? 2 : 0;
        }

        void LoadNote(string md)
        {
            loading = true;
            var lines = NoteFormat.Parse(md);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Count; i++) { if (i > 0) sb.Append('\n'); sb.Append(lines[i].Plain); }
            box.Text = sb.ToString();
            int pos = 0;
            foreach (var ln in lines)
            {
                int start = pos;
                foreach (var r in ln.Runs)
                {
                    box.Select(pos, r.Text.Length);
                    box.SelectionFont = FontFor(ln.Heading, r.B, r.I, r.S);
                    pos += r.Text.Length;
                }
                if (ln.Heading > 0 && ln.Runs.Count == 0) { box.Select(start, 0); box.SelectionFont = FontFor(ln.Heading, false, false, false); }
                pos += 1;   // the line break
            }
            box.Select(box.TextLength, 0);
            box.SelectionFont = baseFont;
            loading = false;
        }

        string Save()
        {
            string t = box.Text;
            var lines = new List<NoteFormat.Line>();
            int i = 0;
            loading = true;
            foreach (var raw in t.Split('\n'))
            {
                var ln = new NoteFormat.Line();
                if (raw.Length > 0) { box.Select(i, 1); ln.Heading = HeadingOf(box.SelectionFont); }
                NoteFormat.Run cur = null;
                for (int k = 0; k < raw.Length; k++)
                {
                    box.Select(i + k, 1);
                    var f = box.SelectionFont ?? baseFont;
                    bool b = f.Bold && ln.Heading == 0, it = f.Italic, st = f.Strikeout;
                    if (cur == null || cur.B != b || cur.I != it || cur.S != st) { cur = new NoteFormat.Run { B = b, I = it, S = st }; ln.Runs.Add(cur); }
                    cur.Text += raw[k];
                }
                lines.Add(ln);
                i += raw.Length + 1;
            }
            loading = false;
            return NoteFormat.Write(lines);
        }

        /// <summary>Bold / italic / strikethrough toggle over the selection (on for all unless all have it); H1 / H2 toggle the lines.</summary>
        void Apply(string k)
        {
            int s0 = box.SelectionStart, n = box.SelectionLength;
            loading = true;
            if (k == "H1" || k == "H2")
            {
                int want = k == "H1" ? 1 : 2;
                int a = box.GetLineFromCharIndex(s0), z = box.GetLineFromCharIndex(s0 + Math.Max(0, n - 1));
                box.Select(box.GetFirstCharIndexFromLine(a), 1);
                bool off = HeadingOf(box.SelectionFont) == want;
                for (int ln = a; ln <= z; ln++)
                {
                    int st = box.GetFirstCharIndexFromLine(ln);
                    int en = ln + 1 < box.Lines.Length ? box.GetFirstCharIndexFromLine(ln + 1) - 1 : box.TextLength;
                    for (int c = st; c < en; c++)
                    {
                        box.Select(c, 1);
                        var f = box.SelectionFont ?? baseFont;
                        box.SelectionFont = FontFor(off ? 0 : want, false, f.Italic, f.Strikeout);
                    }
                }
            }
            else if (n > 0)
            {
                Func<Font, bool> has = f => k == "B" ? f.Bold : k == "I" ? f.Italic : f.Strikeout;
                bool all = true;
                for (int c = s0; c < s0 + n && all; c++) { box.Select(c, 1); if (!has(box.SelectionFont ?? baseFont)) all = false; }
                for (int c = s0; c < s0 + n; c++)
                {
                    box.Select(c, 1);
                    var f = box.SelectionFont ?? baseFont;
                    int h = HeadingOf(f);
                    bool b = k == "B" ? !all : f.Bold && h == 0, i = k == "I" ? !all : f.Italic, s = k == "S" ? !all : f.Strikeout;
                    box.SelectionFont = FontFor(h, b, i, s);
                }
            }
            box.Select(s0, n);
            loading = false;
            ShowBar();
        }

        /// <summary>The format bar floats just above the selection while something is selected.</summary>
        void ShowBar()
        {
            if (box.SelectionLength == 0) { bar.Visible = false; return; }
            var p = box.GetPositionFromCharIndex(box.SelectionStart);
            int x = Math.Max(Padding.Left, Math.Min(ClientSize.Width - bar.Width - Padding.Right, box.Left + p.X - bar.Width / 3));
            int y = box.Top + p.Y - bar.Height - (int)(4 * scale);
            if (y < (int)(2 * scale))
            {
                var e = box.GetPositionFromCharIndex(box.SelectionStart + box.SelectionLength);
                y = box.Top + e.Y + (int)(baseFont.Height * 1.2f);
            }
            bar.Location = new Point(x, Math.Max(0, Math.Min(ClientSize.Height - bar.Height, y)));
            // which styles the selection already has
            var f = box.SelectionFont;
            foreach (var b in barButtons)
            {
                string k = (string)b.Tag;
                bool on = f != null && (k == "B" ? f.Bold && HeadingOf(f) == 0 : k == "I" ? f.Italic : k == "S" ? f.Strikeout : HeadingOf(f) == (k == "H1" ? 1 : 2));
                b.BackColor = on ? Color.FromArgb(10, 132, 255) : bar.BackColor;
            }
            bar.Visible = true;
            bar.BringToFront();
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
            string t = save ? Save().TrimEnd() : null;
            BeginInvoke((MethodInvoker)delegate { Close(); done(t); });
        }
    }
}
