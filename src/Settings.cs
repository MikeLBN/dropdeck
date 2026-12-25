using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DropDeck
{
    /// <summary>Settings window (WPF, so the real SF Pro renders). Runs in its own process: DropDeck.exe --settings.</summary>
    static class SettingsApp
    {
        public static void Run()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Run(new SettingsWindow(App.ConfigFilePath()));
        }

        /// <summary>CI: renders every page to PNG so the look can be checked without a desktop.</summary>
        public static void RenderPages(string configPath, string outDir)
        {
            Directory.CreateDirectory(outDir);
            var w = new SettingsWindow(configPath);
            var shots = new List<string[]>();
            foreach (var p in SettingsWindow.Pages) shots.Add(new[] { p, "dark" });
            shots.Add(new[] { "General", "light" });
            shots.Add(new[] { "Actions", "dark", "Convert" });   // a tile that opens more tiles, and one inside it
            shots.Add(new[] { "Actions", "dark", "WebP" });
            shots.Add(new[] { "Quick toggles", "light" });
            foreach (var shot in shots)
            {
                string p = shot[0];
                w.PreviewTheme(shot[1]);
                SettingsWindow.PreviewAction = shot.Length > 2 ? shot[2] : null;
                w.ShowPage(p);
                var root = w.DetachRoot();
                root.Measure(new Size(920, 1100));
                root.Arrange(new Rect(0, 0, 920, 1100));
                root.UpdateLayout();
                var bmp = new RenderTargetBitmap(1380, 1650, 144, 144, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(Path.Combine(outDir, "settings-" + p.ToLowerInvariant().Replace(' ', '-') + (shot[1] == "light" ? "-light" : "") + (shot.Length > 2 ? "-" + shot[2].ToLowerInvariant() : "") + ".png"))) enc.Save(f);
            }
        }
    }

    sealed class SettingsWindow : Window
    {
        // controls (things you use) first, then settings (how DropDeck behaves)
        public static readonly string[] Pages = { "Calendar", "Alarms", "General", "Island", "Quick toggles", "Notifications", "Clipboard", "Clipboard history", "Folders", "Actions", "Tools", "About" };
        static readonly string[] PageGlyphs = { "calendar", "alarm-clock", "settings", "monitor", "toggle-right", "bell-ring", "clipboard", "history", "folder", "zap", "wrench", "info" };
        const int FirstSettingsPage = 2;

        readonly string path;
        Config cfg;
        readonly DispatcherTimer saveT = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly DispatcherTimer savedT = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        bool loading;
        Grid root;
        Border side;
        Dictionary<string, SolidColorBrush> pal;
        readonly ResourceDictionary res;
        readonly StackPanel pageHost = new StackPanel { Margin = new Thickness(32, 26, 32, 40), MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ScrollViewer scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBlock savedLabel = new TextBlock { FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0) };
        readonly Dictionary<string, RadioButton> nav = new Dictionary<string, RadioButton>();
        string page;
        int segN;
        ActionDef selAction;
        internal static string PreviewAction;   // CI: the action to show
        ActionDef undoAction; int undoIndex = -1; List<ActionDef> undoList;
        bool stacked;   // narrow editor column: labels above their fields

        public SettingsWindow(string path)
        {
            this.path = path;
            Title = App.SettingsTitle;
            Topmost = true;   // stays on top while it's open (the island sits just under it)
            Width = 920; Height = 680; MinWidth = 760; MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            LoadConfig();

            res = (ResourceDictionary)XamlReader.Parse(Xaml);
            root = new Grid { Resources = res };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            side = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
            var sp = new DockPanel { Margin = new Thickness(14, 20, 14, 16), LastChildFill = true };
            side.Child = sp;

            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 20) };
            var pill = new Border { Width = 34, Height = 18, CornerRadius = new CornerRadius(9), Background = Br("#0A0A0C"), Margin = new Thickness(0, 0, 10, 0) };
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 5, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, "Accent");
            pill.Child = dot;
            head.Children.Add(pill);
            head.Children.Add(new TextBlock { Text = "DropDeck", FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(head, Dock.Top);
            sp.Children.Add(head);

            savedLabel.Text = "Changes apply instantly";
            DockPanel.SetDock(savedLabel, Dock.Bottom);
            sp.Children.Add(savedLabel);

            var navPanel = new StackPanel();
            for (int i = 0; i < Pages.Length; i++)
            {
                if (i == 0 || i == FirstSettingsPage)
                {
                    var grpHead = new TextBlock { Text = i == 0 ? "CONTROLS" : "SETTINGS", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, i == 0 ? 4 : 18, 0, 6) };
                    grpHead.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
                    navPanel.Children.Add(grpHead);
                }
                string name = Pages[i];
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var navIcon = Ico(PageGlyphs[i], 17, null);
                navIcon.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(navIcon);
                row.Children.Add(new TextBlock { Text = name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                var rb = new RadioButton { Content = row, GroupName = "nav", Style = (Style)res["Nav"] };
                rb.Click += delegate { ShowPage(name); };
                nav[name] = rb;
                navPanel.Children.Add(rb);
            }
            sp.Children.Add(navPanel);

            scroller.Content = pageHost;
            Grid.SetColumn(scroller, 1);
            root.Children.Add(side);
            root.Children.Add(scroller);
            Content = root;

            ApplyLook();
            saveT.Tick += delegate { saveT.Stop(); Save(); };
            savedT.Tick += delegate { savedT.Stop(); savedLabel.Text = "Changes apply instantly"; savedLabel.Foreground = P("Faint"); };
            ShowPage("General");
            evSaveT.Tick += delegate { SaveEventsNow(); };
            reqT.Tick += delegate { CheckRequest(); };
            reqT.Start();
            Activated += delegate { CheckRequest(); };
            CheckRequest();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (saveT.IsEnabled) { saveT.Stop(); Save(); }   // don't lose the last change
            if (evSaveT.IsEnabled) SaveEventsNow();
            if (alSaveT.IsEnabled) { alSaveT.Stop(); try { AlarmStore.Save(alarmList); } catch { } }
            base.OnClosing(e);
        }

        public void PreviewTheme(string t)
        {
            cfg.settingsTheme = t;
            ApplyLook();
        }

        public Grid DetachRoot()
        {
            if (Content == root) Content = null;
            return root;
        }

        // ---- config ------------------------------------------------------------------------

        void LoadConfig()
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Config.DefaultJson(), new System.Text.UTF8Encoding(false));
            }
            Config.ForgetToken(path);
            string err;
            cfg = Config.Load(path, out err);
            if (err == null && cfg.Upgrade()) { try { cfg.Save(path); } catch { } }
        }

        void Changed()
        {
            if (loading) return;
            saveT.Stop();
            saveT.Start();
        }

        void Save()
        {
            try
            {
                cfg.Normalize();
                // the island arranges itself while this window is open: keep its layout, not the one loaded with this window
                try
                {
                    string e2;
                    var disk = Config.Load(path, out e2);
                    if (e2 == null && disk != null && disk.island != null)
                    {
                        cfg.island.order = disk.island.order;
                        cfg.island.place = disk.island.place;
                        cfg.island.tileSizes = disk.island.tileSizes;
                        var arranged = disk.island.info.Select(x => (x ?? "").ToLowerInvariant()).ToList();
                        cfg.island.info = cfg.island.info.OrderBy(x => { int o = arranged.IndexOf((x ?? "").ToLowerInvariant()); return o < 0 ? int.MaxValue : o; }).ToList();
                        var aq = disk.island.quick ?? new List<string>();
                        cfg.island.quick = cfg.island.quick.OrderBy(x => { int o = aq.IndexOf(x); return o < 0 ? int.MaxValue : o; }).ToList();
                    }
                    // moved up or down in the list: they trade places in the island
                    foreach (var s in swaps) Toggles.Swap(cfg.island, s.Key, s.Value);
                    swaps.Clear();
                }
                catch { }
                cfg.Save(path);
                savedLabel.Text = "✓  Saved";
                savedLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                savedT.Stop(); savedT.Start();
            }
            catch (Exception ex)
            {
                savedLabel.Text = "Couldn't save: " + ex.Message;
                savedLabel.Foreground = Br("#FF3B30");
            }
        }

        static readonly string[] PalKeys = { "Bg", "Side", "SideBorder", "Card", "Text", "Sub", "Faint", "Sep", "Ctrl", "SegSel", "Field", "FieldFocus", "NavHover", "ListHover", "ListSel", "TrackOff", "ScrollThumb", "Popup" };
        static readonly string[] Light = { "#F2F2F7", "#E9E9EE", "#D9D9DE", "#FFFFFF", "#1C1C1E", "#6C6C70", "#8E8E93", "#E5E5EA", "#E9E9EE", "#FFFFFF", "#F2F2F7", "#FFFFFF", "#DCDCE1", "#F2F2F7", "#E5E5EA", "#E3E3E8", "#C7C7CC", "#FFFFFF" };
        static readonly string[] Dark = { "#1C1C1E", "#252527", "#38383A", "#2C2C2E", "#F2F2F7", "#AEAEB2", "#8E8E93", "#3A3A3C", "#3A3A3C", "#636366", "#3A3A3C", "#1C1C1E", "#38383A", "#3A3A3C", "#48484A", "#48484A", "#5A5A5E", "#2C2C2E" };

        bool IsDark()
        {
            string t = (cfg.settingsTheme ?? "dark").ToLowerInvariant();
            if (t == "light") return false;
            if (t == "system")
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                        return v is int && (int)v == 0;
                    }
                }
                catch { return false; }
            }
            return true;
        }

        SolidColorBrush P(string key) { return pal[key]; }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        /// <summary>Tells the island what to show while a setting is being changed: 1 = the closed island (clock), 0 = back to the opened one.</summary>
        static void PreviewIsland(int what)
        {
            var h = FindWindow(null, "DropDeck");
            if (h != IntPtr.Zero) PostMessage(h, RegisterWindowMessage("DropDeck.CCPreview"), (IntPtr)what, IntPtr.Zero);
        }

        readonly DispatcherTimer previewOffT = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };

        /// <summary>While the mouse is over this card, the island shows its closed (clock) view, so changes there show live.</summary>
        void PreviewsClosed(StackPanel card)
        {
            var b = card.Parent as Border;
            if (b == null) return;
            previewOffT.Tick -= PreviewOff; previewOffT.Tick += PreviewOff;
            b.MouseEnter += delegate { previewOffT.Stop(); PreviewIsland(1); };
            b.MouseLeave += delegate { previewOffT.Stop(); previewOffT.Start(); };
            b.Unloaded += delegate { previewOffT.Stop(); PreviewIsland(0); };
        }

        void PreviewOff(object s, EventArgs e) { previewOffT.Stop(); PreviewIsland(0); }

        void DarkTitleBar()
        {
            try
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                if (h == IntPtr.Zero) return;
                int on = IsDark() ? 1 : 0;
                DwmSetWindowAttribute(h, 20, ref on, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
            catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DarkTitleBar();
        }

        void ApplyLook()
        {
            var cols = IsDark() ? Dark : Light;
            pal = new Dictionary<string, SolidColorBrush>();
            for (int i = 0; i < PalKeys.Length; i++)
            {
                var b = Br(cols[i]);
                pal[PalKeys[i]] = b;
                res[PalKeys[i]] = b;
            }
            root.Background = P("Bg");
            side.Background = P("Side");
            side.BorderBrush = P("SideBorder");
            savedLabel.Foreground = P("Faint");
            root.SetResourceReference(TextElement.ForegroundProperty, "Text");
            DarkTitleBar();
            res["Accent"] = new SolidColorBrush(ToColor(cfg.accent, "#0A84FF"));
            TextElement.SetFontFamily(root, UiFont(cfg.font));
            TextElement.SetFontSize(root, 13);
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
        }

        static FontFamily UiFont(string f)
        {
            if (string.IsNullOrWhiteSpace(f) || f.Equals("SF Pro", StringComparison.OrdinalIgnoreCase) || f.Equals("Blink", StringComparison.OrdinalIgnoreCase)
                || f.Equals("BlinkMacSystemFont", StringComparison.OrdinalIgnoreCase))
                return new FontFamily("SF Pro Text, SF Pro, SF Pro Display, Segoe UI Variable Text, Segoe UI");
            return new FontFamily(f + ", Segoe UI");
        }

        static Geometry IconGeometry(string data)
        {
            var g = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var part in data.Split('|')) g.Children.Add(Geometry.Parse(part));   // each part like its own <path>
            g.Freeze();
            return g;
        }

        /// <summary>A Lucide icon as WPF vector shapes; stroke follows the parent control's text colour when <paramref name="stroke"/> is null.</summary>
        static FrameworkElement Ico(string name, double size, Brush stroke)
        {
            KeyValuePair<bool, string> d;
            if (!VectorIcons.Data.TryGetValue(name ?? "", out d) && !VectorIcons.Data.TryGetValue("star", out d)) return new Border { Width = size, Height = size };
            var path = new System.Windows.Shapes.Path
            {
                Data = IconGeometry(d.Value),
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            if (stroke != null) path.Stroke = stroke;
            else path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
                { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
            if (d.Key) path.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Stroke") { Source = path });
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, SnapsToDevicePixels = true };
        }

        /// <summary>Text field plus a themed drop-down list of installed fonts (the stock ComboBox ignores dark mode).</summary>
        FrameworkElement FontPicker()
        {
            var dp = new DockPanel { Width = 250 };
            var box = Field(cfg.font, double.NaN, v => { cfg.font = v.Trim(); ApplyLook(); });
            var btn = Btn("", false, null);
            btn.Content = Ico("chevron-down", 14, null);
            btn.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(btn, Dock.Right);
            var list = new ListBox { MaxHeight = 300, Width = 270, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var all = new List<string> { "SF Pro" };
            try { all.AddRange(Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n).Where(n => n != "SF Pro")); } catch { }
            // a filter on top; starred fonts first (click the star to add or remove one)
            var filter = new TextBox { Margin = new Thickness(2, 2, 2, 6), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Filter fonts" };
            var hint = new TextBlock { Text = "Filter…", Foreground = P("Sub"), IsHitTestVisible = false, Margin = new Thickness(10, 0, 0, 4), VerticalAlignment = VerticalAlignment.Center };
            var filterBox = new Grid();
            filterBox.Children.Add(filter);
            filterBox.Children.Add(hint);
            bool building = false;
            Action fill = null;
            fill = () =>
            {
                building = true;
                list.Items.Clear();
                string q = filter.Text.Trim();
                hint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                var favs = cfg.fontFavorites ?? new List<string>();
                var shown = all.Where(n => q.Length == 0 || n.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                               .OrderBy(n => favs.Contains(n) ? 0 : 1).ThenBy(n => n == "SF Pro" ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var n in shown)
                {
                    string name = n;
                    bool fav = favs.Contains(name);
                    var star = new Border { Width = 22, Height = 22, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = fav ? "Remove from favorites" : "Add to favorites",
                        Child = Ico("star", 13, fav ? new SolidColorBrush(Color.FromRgb(255, 204, 0)) : P("Sub")), Opacity = fav ? 1 : 0.55 };
                    star.PreviewMouseLeftButtonDown += (s, e) =>
                    {
                        e.Handled = true;   // starring doesn't pick the font
                        if (!cfg.fontFavorites.Remove(name)) cfg.fontFavorites.Add(name);
                        Changed();
                        fill();
                    };
                    var row = new DockPanel();
                    DockPanel.SetDock(star, Dock.Left);
                    row.Children.Add(star);
                    row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
                    list.Items.Add(new ListBoxItem { Content = row, Tag = name });
                }
                building = false;
            };
            var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
            filter.TextChanged += delegate { fill(); };
            filter.KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter && list.Items.Count > 0) { list.SelectedIndex = 0; }   // Enter: the first match
                else if (e.Key == System.Windows.Input.Key.Escape) popup.IsOpen = false;
            };
            var stack = new DockPanel();
            DockPanel.SetDock(filterBox, Dock.Top);
            stack.Children.Add(filterBox);
            stack.Children.Add(list);
            var frame = new Border { Background = P("Popup"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), BorderBrush = P("Sep"), BorderThickness = new Thickness(1), Child = stack };
            TextElement.SetForeground(frame, P("Text"));
            popup.Child = frame;
            btn.Click += delegate
            {
                filter.Text = "";
                fill();
                foreach (ListBoxItem it in list.Items) if ((string)it.Tag == box.Text) { building = true; list.SelectedItem = it; building = false; list.ScrollIntoView(it); break; }
                popup.IsOpen = true;
                Dispatcher.BeginInvoke((Action)delegate { filter.Focus(); }, DispatcherPriority.Input);
            };
            list.SelectionChanged += delegate
            {
                if (building || !popup.IsOpen || list.SelectedItem == null) return;
                box.Text = (string)((ListBoxItem)list.SelectedItem).Tag;
                popup.IsOpen = false;
                cfg.fontWeight = 400; cfg.fontWidth = "";   // a new font: start from its regular face
                Dispatcher.BeginInvoke((Action)delegate { ShowPage("General"); });   // show the new font's weights and widths
            };
            dp.Children.Add(btn);
            dp.Children.Add(popup);   // zero-size; the text box must stay last so it fills the row
            dp.Children.Add(box);
            return dp;
        }

        /// <summary>
        /// Sound choice: Default, None, Windows' own sounds, or any file (wav, mp3…) via Browse; ▶ previews it.
        /// Stored as "" (default), "none", a file name from Windows\Media, or a full path.
        /// </summary>
        FrameworkElement SoundPicker(string value, string defaultName, bool loops, Action<string> set)
        {
            var dp = new DockPanel { Width = 360 };
            Func<string, string> show = v => string.IsNullOrEmpty(v) ? "Default (" + Path.GetFileNameWithoutExtension(defaultName) + ")"
                                         : string.Equals(v, "none", StringComparison.OrdinalIgnoreCase) ? "None"
                                         : Path.IsPathRooted(v) ? v : Path.GetFileNameWithoutExtension(v);
            string cur = value ?? "";
            var box = new TextBox { Text = show(cur), IsReadOnly = true, VerticalContentAlignment = VerticalAlignment.Center };
            Action<string> choose = v => { cur = v; box.Text = show(v); set(v); Changed(); };

            var play = Btn("", false, null);
            play.Content = Ico("play", 14, null);
            play.Margin = new Thickness(6, 0, 0, 0);
            play.ToolTip = "Preview";
            bool playing = false;
            play.Click += delegate
            {
                if (playing) { Sound.Stop(); playing = false; play.Content = Ico("play", 14, null); return; }
                Sound.Play(Sound.Resolve(cur, defaultName), false, cfg.sounds.volume);
                playing = true; play.Content = Ico("x", 14, null);
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t.Tick += delegate { t.Stop(); if (playing) { Sound.Stop(); playing = false; play.Content = Ico("play", 14, null); } };
                t.Start();
            };
            DockPanel.SetDock(play, Dock.Right);

            var browse = Btn("Browse…", false, null);
            browse.Margin = new Thickness(6, 0, 0, 0);
            browse.Click += delegate
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Sounds (*.wav;*.mp3;*.wma;*.m4a;*.ogg)|*.wav;*.mp3;*.wma;*.m4a;*.ogg|All files|*.*", CheckFileExists = true };
                try { d.InitialDirectory = Sound.MediaDir; } catch { }
                if (d.ShowDialog(this) == true) choose(d.FileName);
            };
            DockPanel.SetDock(browse, Dock.Right);

            var btn = Btn("", false, null);
            btn.Content = Ico("chevron-down", 14, null);
            btn.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(btn, Dock.Right);
            var list = new ListBox { MaxHeight = 320, Width = 300, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var values = new List<string> { "", "none" };
            try { foreach (var f in Directory.GetFiles(Sound.MediaDir, "*.wav").Select(Path.GetFileName).OrderBy(n => n)) values.Add(f); } catch { }
            foreach (var v in values) list.Items.Add(show(v));
            var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
            var frame = new Border { Background = P("Popup"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), BorderBrush = P("Sep"), BorderThickness = new Thickness(1), Child = list };
            TextElement.SetForeground(frame, P("Text"));
            popup.Child = frame;
            btn.Click += delegate { int i = values.IndexOf(cur); list.SelectedIndex = i; if (i >= 0) list.ScrollIntoView(list.Items[i]); popup.IsOpen = true; };
            list.SelectionChanged += delegate
            {
                if (!popup.IsOpen || list.SelectedIndex < 0) return;
                choose(values[list.SelectedIndex]);
                popup.IsOpen = false;
                Sound.Play(Sound.Resolve(cur, defaultName), false, cfg.sounds.volume);   // hear what you picked
            };
            box.PreviewMouseLeftButtonDown += delegate { btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };

            dp.Children.Add(play);
            dp.Children.Add(browse);
            dp.Children.Add(btn);
            dp.Children.Add(popup);
            dp.Children.Add(box);
            return dp;
        }

        // ---- pages -------------------------------------------------------------------------

        public void ShowPage(string name)
        {
            if (name != "Folders") undoAction = null;
            page = name;
            loading = true;
            RadioButton rb;
            if (nav.TryGetValue(name, out rb)) rb.IsChecked = true;
            pageHost.Children.Clear();
            pageHost.Children.Add(new TextBlock { Text = name, FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 18) });
            switch (name)
            {
                case "General": PageGeneral(); break;
                case "Island": PageIsland(); break;
                case "Quick toggles": PageToggles(); break;
                case "Clipboard": PageClipboard(); break;
                case "Clipboard history": PageClipHistory(); break;
                case "Folders": PageFolders(); break;
                case "Actions": PageActions(); break;
                case "Tools": PageTools(); break;
                case "About": PageAbout(); break;
                case "Calendar": PageCalendar(); break;
                case "Alarms": PageAlarms(); break;
                case "Notifications": PageNotifications(); break;
            }
            scroller.ScrollToTop();
            loading = false;
        }

        void PageGeneral()
        {
            Caption("Appearance");
            var c = Card();
            Row(c, "Size", "Scales the whole island", SliderBox(50, 200, cfg.scale * 100, 5, v => v.ToString("0") + "%", v => cfg.scale = v / 100));
            Row(c, "Max width", "How wide the opened island and drop panel get", SliderBox(320, 640, cfg.maxWidth, 10, v => v.ToString("0") + " px", v => cfg.maxWidth = (int)v));
            Row(c, "Font", null, FontPicker());
            // what this font actually comes in: only its own weights, and widths only if it has them
            // what Windows says this font really has (DirectWrite): only those weights and widths are offered
            var faces = FontFaces.Of(cfg.font);
            var stretches = faces.Select(f => f.Stretch).Distinct().OrderBy(x => x).ToList();
            int curStretch;
            if (!int.TryParse(cfg.fontWidth, out curStretch) || !stretches.Contains(curStretch)) curStretch = stretches.Contains(5) ? 5 : stretches.FirstOrDefault();
            if (stretches.Count > 1)
                Row(c, "Width", "The font's own narrow / wide faces", Seg(stretches.Select(s => FontFaces.StretchNames[Math.Max(1, Math.Min(9, s))]).ToArray(),
                    stretches.Select(s => s.ToString()).ToArray(), curStretch.ToString(),
                    v => { cfg.fontWidth = v == "5" ? "" : v; Dispatcher.BeginInvoke((Action)delegate { ShowPage("General"); }); }));   // weights can differ per width
            var weights = faces.Where(f => f.Stretch == curStretch).Select(f => f.Weight).Distinct().OrderBy(x => x).ToList();
            if (weights.Count > 1)
            {
                int cur = weights.OrderBy(w => Math.Abs(w - cfg.fontWeight)).First();
                Row(c, "Weight", "The font's own weights; all text shifts together, bold stays bolder", SliderBox(0, weights.Count - 1, weights.IndexOf(cur), 1,
                    v => FontFaces.WeightName(weights[Math.Max(0, Math.Min(weights.Count - 1, (int)Math.Round(v)))]),
                    v => cfg.fontWeight = weights[Math.Max(0, Math.Min(weights.Count - 1, (int)Math.Round(v)))]));
            }
            Row(c, "Letter spacing", "In % of each text's size, so big and small text open up alike", SliderBox(-10, 30, cfg.fontTracking, 1,
                v => (v > 0 ? "+" : "") + v.ToString("0") + "%", v => cfg.fontTracking = Math.Round(v)));
            Row(c, "Background opacity", "Lower = see-through", SliderBox(20, 100, cfg.bgOpacity * 100, 5, v => v.ToString("0") + "%", v => cfg.bgOpacity = v / 100));
            Row(c, "Control Center", "Light or dark look for this window", Seg(new[] { "Dark", "Light", "System" }, new[] { "dark", "light", "system" }, cfg.settingsTheme ?? "dark", v =>
            {
                cfg.settingsTheme = v;
                ApplyLook();
                Dispatcher.BeginInvoke(new Action(() => ShowPage("General")));
            }));
            Row(c, "Accent color", "Drop zone, progress and highlights", AccentPicker());

            Caption("Position");
            c = Card();
            Row(c, "Where", "Click a spot on the screen", PositionPicker());
            Row(c, "Shape", "Notch: a Firefox-style tab hanging from the screen edge",
                Seg(new[] { "Island", "Notch" }, new[] { "pill", "notch" }, cfg.island.style, v => cfg.island.style = v));
            Row(c, "Distance from edge", "Also the margin from the side in a corner (a notch always touches the edge)", SliderBox(0, 48, cfg.offset, 1, v => v.ToString("0") + " px", v => cfg.offset = (int)v));
            int n = 1;
            try { n = System.Windows.Forms.Screen.AllScreens.Length; } catch { }
            var labels = new List<string> { "Main" };
            var values = new List<string> { "primary" };
            for (int i = 1; i <= Math.Max(1, n); i++) { labels.Add(i.ToString()); values.Add(i.ToString()); }
            Row(c, "Screen", "Where the island lives when idle", Seg(labels.ToArray(), values.ToArray(), cfg.island.monitor, v => cfg.island.monitor = v));

            Caption("Behavior");
            c = Card();
            var startup = ToggleDirect(Startup.IsEnabled(), Startup.Set);
            startup.Click += delegate { startup.IsChecked = Startup.IsEnabled(); };   // show what Windows will really do
            Row(c, "Start with Windows", null, startup);
            Row(c, "Hide during full-screen apps", "Games, full-screen video, presentations", Toggle(cfg.hideInFullscreen, v => cfg.hideInFullscreen = v));
            Row(c, "Drag detection", "Smart: real file drags. Always: any mouse drag. Edge: only when you drag onto the island.",
                Seg(new[] { "Smart", "Always", "Edge" }, new[] { "smart", "always", "edge" }, cfg.dragDetection, v => cfg.dragDetection = v));
            Row(c, "Tiles per row", "Action tiles side by side when you drop files or copy something (fewer only if they'd get too small to read)", SliderBox(1, 5, cfg.columns, 1, v => v.ToString("0"), v => cfg.columns = (int)v));
        }

        void PageIsland()
        {
            var i = cfg.island;
            Caption("Closed island");
            var c = Card();
            PreviewsClosed(c);
            Row(c, "Show the clock", "Off: the island only appears for drops, copies, jobs and pop-ups", Toggle(i.enabled, v => i.enabled = v));
            Row(c, "Show the date next to the time", null, Toggle(i.showDate, v => i.showDate = v));
            Row(c, "Time format", "HH:mm, HH:mm:ss, h:mm tt …", Field(i.timeFormat, 160, v => i.timeFormat = v));
            Row(c, "Date format", "dddd, d MMMM · ddd d MMM · dd.MM.yyyy …", Field(i.dateFormat, 160, v => i.dateFormat = v));
            Row(c, "Language for dates", "en-GB, pl-PL …", Field(i.culture, 160, v => i.culture = v));
            Row(c, "Show what's playing", "Album art, title and time left. Opens to controls, seek bar and the source app.", Toggle(i.media, v => i.media = v));
            Row(c, "Clock size", "The closed island / notch while it shows just the clock (media, timers and pop-ups keep the normal size)", SliderBox(50, 200, i.closedScale * 100, 5, v => v.ToString("0") + "%", v => i.closedScale = v / 100));
            Row(c, "Opacity under the mouse", "It fades so you can click what's underneath", SliderBox(0, 100, i.ghostOpacity * 100, 5, v => v.ToString("0") + "%", v => i.ghostOpacity = v / 100));
            Row(c, "Stealth", "Hidden while there's nothing to show; appears when the mouse comes near. Same as Stealth in the island's right-click menu", Toggle(i.stealth, v => i.stealth = v));

            Caption("Opened island");
            c = Card();
            Row(c, "Open after resting the mouse", "On the island or at the very top edge", SliderBox(0, 1500, i.peekDwellMs, 50, v => v.ToString("0") + " ms", v => i.peekDwellMs = (int)v));
            Row(c, "Keep the island open", "Same as Keep open in the island's right-click menu", Toggle(i.keepOpen, v => i.keepOpen = v));
            Row(c, "Stopwatch, timer and alarms", "Click the time in the opened island. The date opens a calendar.", Toggle(i.tools, v => i.tools = v));
            var chips = new WrapPanel();
            var quick = new WrapPanel();
            var quickNames = new List<string[]>();
            foreach (var t in i.toggles) quickNames.Add(new[] { Toggles.Key(t), t.name.Length > 0 ? t.name : "(unnamed)" });
            foreach (var kv in new[] { new[] { "mic", "Microphone" }, new[] { "cam", "Camera" }, new[] { "bluetooth", "Bluetooth" }, new[] { "hotspot", "Mobile hotspot" }, new[] { "nightlight", "Night light" }, new[] { "airplane", "Airplane mode" }, new[] { "location", "Location" }, new[] { "energysaver", "Energy saver" }, new[] { "notes", "Notes" } }.Concat(quickNames))
            {
                string key = kv[0];
                var cb = new CheckBox { Content = kv[1], Style = (Style)res["Chip"], IsChecked = i.quick.Contains(key) };
                cb.Click += delegate
                {
                    i.quick.Remove(key);
                    if (cb.IsChecked == true) i.quick.Add(key);
                    Changed();
                };
                quick.Children.Add(cb);
            }
            WideRow(c, "Quick settings", "Round buttons; drag them anywhere in the island. Microphone mutes every mic; Camera blocks apps from it; Night light is DropDeck's own warm screen (Windows has no switch for its night light); Location is Windows' “let apps access your location”; Energy saver switches on battery (by its automatic threshold); plugged in, Windows doesn't let apps switch it, so it opens Windows' energy saver settings. The closed island shows the mic / camera only while something uses them: red if muted / blocked.", quick);
            foreach (var kv in new[] { new[] { "cpu", "CPU" }, new[] { "gpu", "GPU" }, new[] { "ram", "Memory" }, new[] { "battery", "Battery" }, new[] { "volume", "Volume" }, new[] { "net", "Network speed" }, new[] { "uptime", "Uptime" }, new[] { "brightness", "Brightness" } })
            {
                string key = kv[0];
                var cb = new CheckBox { Content = kv[1], Style = (Style)res["Chip"], IsChecked = i.info.Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase)) };
                cb.Click += delegate
                {
                    // keep the order you arranged in the island; a newly switched-on tile goes at the end
                    i.info.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase) || (key == "net" && string.Equals(x, "network", StringComparison.OrdinalIgnoreCase)));
                    if (cb.IsChecked == true) i.info.Add(key);
                    Changed();
                };
                chips.Children.Add(cb);
            }
            WideRow(c, "Tiles", "In the island: drag a tile to move it, drag its right edge to make it wider or narrower. Hover for details. Click: Task Manager (Network opens Resource Monitor). Volume: scroll to change, click to mute. Brightness: scroll to change (built-in screens, and monitors with DDC/CI).", chips);
            // a tile per drive: every drive this PC has now, plus any switched on that isn't connected right now
            var drives = new WrapPanel();
            var letters = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (var d in System.IO.DriveInfo.GetDrives())
                {
                    if (d.DriveType != System.IO.DriveType.Fixed && d.DriveType != System.IO.DriveType.Removable && d.DriveType != System.IO.DriveType.Network) continue;
                    string label = "";
                    if (d.DriveType != System.IO.DriveType.Network) { try { if (d.IsReady) label = d.VolumeLabel; else continue; } catch { continue; } }
                    string l = d.Name.Substring(0, 1).ToUpperInvariant();
                    letters.Add(new KeyValuePair<string, string>("drive:" + l.ToLowerInvariant(), l + ":" + (label.Length > 0 ? " " + label : "")));
                }
            }
            catch { }
            foreach (var x in i.info.Where(x => x != null && x.StartsWith("drive:", StringComparison.OrdinalIgnoreCase)))
                if (!letters.Any(kv => string.Equals(kv.Key, x, StringComparison.OrdinalIgnoreCase)))
                    letters.Add(new KeyValuePair<string, string>(x.ToLowerInvariant(), x.Substring(6).ToUpperInvariant() + ": (not connected)"));
            foreach (var kv in letters.OrderBy(kv => kv.Key))
            {
                string key = kv.Key;
                var cb = new CheckBox { Content = kv.Value, Style = (Style)res["Chip"], IsChecked = i.info.Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase)) };
                cb.Click += delegate
                {
                    i.info.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                    if (cb.IsChecked == true) i.info.Add(key);
                    Changed();
                };
                drives.Children.Add(cb);
            }
            WideRow(c, "Drive tiles", "A tile for each drive you pick: free space, and on hover its name and how full it is. Click opens it in Explorer. A drive that isn't connected just doesn't show.", drives);
        }

        void PageClipboard()
        {
            var cl = cfg.clipboard;
            var c = Card();
            Row(c, "React to copying", "Shows what you copied with matching actions", Toggle(cl.enabled, v => cl.enabled = v));
            Row(c, "Show the “Copied” pill for", "Off: copied things only show in the opened island",
                SliderBox(0, 15, cl.seconds, 1, v => v < 0.5 ? "Off" : v.ToString("0") + " s", v => cl.seconds = v));
            var chips = new WrapPanel();
            foreach (var kv in new[] { new[] { "files", "Files" }, new[] { "image", "Pictures" }, new[] { "text", "Text & links" } })
            {
                string key = kv[0];
                var cb = new CheckBox { Content = kv[1], Style = (Style)res["Chip"], IsChecked = cfg.ClipType(key) };
                cb.Click += delegate
                {
                    cl.types.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                    if (cb.IsChecked == true) cl.types.Add(key);
                    Changed();
                };
                chips.Children.Add(cb);
            }
            WideRow(c, "React to", null, chips);

            Caption("Ignored apps");
            c = Card();
            var box = new TextBox { Text = string.Join("\r\n", cl.ignoreProcesses), AcceptsReturn = true, Height = 110, TextWrapping = TextWrapping.NoWrap,
                                    VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            box.TextChanged += delegate
            {
                if (loading) return;
                cl.ignoreProcesses = box.Text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                Changed();
            };
            WideRow(c, "Never react to copies from these programs", "One per line, e.g. KeePass.exe. Password managers that mark their copies are ignored automatically.", box);
        }

        static readonly string[] Shortcuts = { "off", "Win+Alt+V", "Ctrl+Shift+V", "Ctrl+Alt+V" };

        void PageClipHistory()
        {
            var h = cfg.clipHistory;
            Para("DropDeck can remember what you copy, so you can pick it again later. It stays on this PC and is never sent anywhere.");
            var c = Card();
            Row(c, "Keep a clipboard history", "Off: nothing is remembered, and switching it off forgets everything in it", Toggle(h.enabled, v => h.enabled = v));
            var labels = Shortcuts.Select(x => x == "off" ? "None" : x).ToList();
            var values = Shortcuts.ToList();
            if (!values.Any(x => string.Equals(x, h.shortcut, StringComparison.OrdinalIgnoreCase))) { labels.Add(h.shortcut); values.Add(h.shortcut); }   // one typed into the settings file
            Row(c, "Shortcut", "Opens the history from any app. It's also in the island's right-click menu and the tray menu.",
                Seg(labels.ToArray(), values.ToArray(), h.shortcut, v => h.shortcut = v));
            Row(c, "Clicking an entry", "Paste: puts it back on the clipboard and pastes it into the window you were in. Enter does the same; right-click or Shift+Enter does the other.",
                Seg(new[] { "Pastes it", "Copies it" }, new[] { "paste", "copy" }, h.click, v => h.click = v));
            Row(c, "Entries to keep", "The oldest go first", SliderBox(10, 500, h.max, 10, v => v.ToString("0"), v => h.max = (int)v));
            var chips = new WrapPanel();
            foreach (var kv in new[] { new[] { "text", "Text & links" }, new[] { "image", "Pictures" }, new[] { "files", "Files" } })
            {
                string key = kv[0];
                var cb = new CheckBox { Content = kv[1], Style = (Style)res["Chip"], IsChecked = cfg.HistType(key) };
                cb.Click += delegate
                {
                    h.types.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                    if (cb.IsChecked == true) h.types.Add(key);
                    Changed();
                };
                chips.Children.Add(cb);
            }
            WideRow(c, "Remember", "Files are kept as their paths, not copies of the files", chips);
            Row(c, "Keep it after a restart", "Saved in your user folder (AppData\\Roaming\\DropDeck). Off: forgotten when DropDeck or Windows restarts.", Toggle(h.keep, v => h.keep = v));

            Caption("Privacy");
            c = Card();
            Row(c, "Never kept", "Anything a password manager marks as private, and copies from the apps on the Clipboard page's ignore list", null);
            var clear = Btn("Clear history", false, null);
            clear.Margin = new Thickness(0);
            clear.Click += delegate
            {
                ClipHistoryManager.RequestClear();
                clear.Content = "Cleared";
                clear.IsEnabled = false;
            };
            Row(c, "Clear history", "Forgets everything in it now", clear);
        }

        static bool HasFolder(ActionDef a)
        {
            string t = (a.type ?? "").ToLowerInvariant();
            return t == "copy" || t == "move" || t == "savetext" || t == "saveimage" || t == "openfolder" || !string.IsNullOrEmpty(a.dest);
        }

        void PageFolders()
        {
            Para("Where copy, move, backup and download actions put things. Network paths work (\\\\server\\share), and so do placeholders: {computer}, {date}, {desktop}, {downloads} …");
            if (undoAction != null)
            {
                var undoBar = new Border { Background = P("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 8, 8), Margin = new Thickness(0, 0, 0, 14) };
                var dp = new DockPanel();
                var undo = Btn("Undo", true, delegate
                {
                    undoList.Insert(Math.Min(undoIndex, undoList.Count), undoAction);
                    undoAction = null;
                    Changed();
                    ShowPage("Folders");
                });
                undo.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(undo, Dock.Right);
                dp.Children.Add(undo);
                dp.Children.Add(new TextBlock { Text = "Removed \u201C" + (undoAction.name ?? undoAction.type) + "\u201D", VerticalAlignment = VerticalAlignment.Center });
                undoBar.Child = dp;
                pageHost.Children.Add(undoBar);
            }
            var c = Card();
            int shown = 0;
            foreach (var a in Menus.All(cfg.actions).ToList())
            {
                if (Menus.IsMenu(a) || !HasFolder(a)) continue;
                var act = a;
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(FolderBox(a.dest, v => act.dest = v, 260));
                var del = Btn("", false, delegate
                {
                    undoList = Menus.Siblings(cfg.actions, act);
                    undoIndex = undoList.IndexOf(act);
                    undoAction = act;
                    undoList.Remove(act);
                    Changed();
                    ShowPage("Folders");
                });
                del.Content = Ico("trash-2", 15, null);
                del.ToolTip = "Remove this target";
                del.Margin = new Thickness(6, 0, 0, 0);
                line.Children.Add(del);
                Row(c, Menus.FullName(a, a.type), TypeLabel(a), line);
                shown++;
            }
            if (shown == 0) Row(c, "No actions use a folder yet", null, null);

            Caption("Add a target");
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            bar.Children.Add(Btn("Copy to a folder…", false, delegate { AddTarget("copy"); }));
            bar.Children.Add(Btn("Move to a folder…", false, delegate { AddTarget("move"); }));
            bar.Children.Add(Btn("7-Zip backup to a folder…", false, delegate { AddTarget("backup"); }));
            pageHost.Children.Add(bar);
        }

        void AddTarget(string kind)
        {
            string p = FolderPicker.Pick(this, "Choose the destination folder", null);
            if (p == null) return;
            string leaf = Path.GetFileName(p.TrimEnd('\\'));
            if (string.IsNullOrEmpty(leaf)) leaf = p;
            var a = new ActionDef { match = new List<string> { "any" }, dest = p };
            if (kind == "backup")
            {
                a.name = "Backup"; a.icon = "backup"; a.type = "run"; a.exe = "7z"; a.outName = "{first}_{date}";
                a.args = "a -t7z -mx=5 -bsp1 -bso0 {out:.7z} {files}"; a.hint = "7z → " + leaf; a.color = "#30D158";
            }
            else
            {
                a.name = leaf; a.icon = kind == "move" ? "move" : "folder"; a.type = kind;
            }
            cfg.actions.Add(a);
            Changed();
            ShowPage("Folders");
        }

        void PageActions()
        {
            Para("Each action is one tile. Tiles only appear when what you drag or copy matches them.");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());

            var left = new StackPanel();
            var listCard = new Border { Background = P("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(6) };
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Height = 470, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            listCard.Child = list;
            left.Children.Add(listCard);
            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            left.Children.Add(bar);
            grid.Children.Add(left);

            var editor = new StackPanel();
            Grid.SetColumn(editor, 2);
            grid.Children.Add(editor);
            pageHost.Children.Add(grid);

            // tiles that open more tiles unfold in the list while they (or one of theirs) are selected
            var rows = new List<ActionDef>();
            bool filling = false;
            Action fill = null, edit = null;
            fill = delegate
            {
                filling = true;
                if (selAction == null || !Menus.All(cfg.actions).Contains(selAction)) selAction = cfg.actions.FirstOrDefault();
                rows = Menus.Rows(cfg.actions, selAction);
                list.Items.Clear();
                foreach (var a in rows) list.Items.Add(ActionItem(a));
                list.SelectedIndex = rows.IndexOf(selAction);
                filling = false;
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            };
            edit = delegate
            {
                editor.Children.Clear();
                if (selAction == null) return;
                BuildEditor(editor, selAction, delegate
                {
                    int keep = rows.IndexOf(selAction);
                    if (keep < 0) return;
                    filling = true;
                    list.Items[keep] = ActionItem(selAction);
                    list.SelectedIndex = keep;
                    filling = false;
                }, delegate { fill(); edit(); });
            };
            list.SelectionChanged += delegate
            {
                if (filling || list.SelectedIndex < 0 || rows[list.SelectedIndex] == selAction) return;
                selAction = rows[list.SelectedIndex];
                // refill once the list is done with this click: other rows fold and unfold
                Dispatcher.BeginInvoke((Action)delegate { fill(); edit(); });
            };
            Action<ActionDef, List<ActionDef>, int> add = (a, into, at) =>
            {
                into.Insert(Math.Max(0, Math.Min(at, into.Count)), a);
                selAction = a; fill(); edit(); Changed();
            };

            bar.Children.Add(Btn("Add", true, delegate
            {
                // inside a menu when one (or one of its tiles) is selected
                var menu = Menus.IsMenu(selAction) ? selAction : selAction == null ? null : selAction.up;
                var a = new ActionDef { name = "New action", icon = "star", type = "copy", match = menu == null ? new List<string> { "any" } : null, up = menu };
                if (menu != null && menu.sub == null) menu.sub = new List<ActionDef>();
                var into = menu == null ? cfg.actions : menu.sub;
                add(a, into, into.Count);
            }));
            bar.Children.Add(Btn("Add menu", false, delegate
            {
                add(new ActionDef { name = "New menu", icon = "layers", type = "menu", sub = new List<ActionDef>() }, cfg.actions, cfg.actions.Count);
            }));
            bar.Children.Add(Btn("Duplicate", false, delegate
            {
                if (selAction == null) return;
                var d = Menus.Clone(selAction);
                d.name = selAction.name + " copy";
                var l = Menus.Siblings(cfg.actions, selAction);
                add(d, l, l.IndexOf(selAction) + 1);
            }));
            bar.Children.Add(Btn("Delete", false, delegate
            {
                if (selAction == null) return;
                var l = Menus.Siblings(cfg.actions, selAction);
                int at = l.IndexOf(selAction);
                l.RemoveAt(at);
                selAction = l.Count > 0 ? l[Math.Min(at, l.Count - 1)] : selAction.up;
                fill(); edit(); Changed();
            }));
            bar.Children.Add(Btn("↑", false, delegate { if (selAction != null && Menus.Move(cfg.actions, selAction, -1)) { fill(); Changed(); } }));
            bar.Children.Add(Btn("↓", false, delegate { if (selAction != null && Menus.Move(cfg.actions, selAction, 1)) { fill(); Changed(); } }));

            if (PreviewAction != null) selAction = Menus.All(cfg.actions).FirstOrDefault(x => x.name == PreviewAction);
            fill();
            edit();
        }

        UIElement ActionItem(ActionDef a)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Left };
            string color = Menus.ColorOf(a);
            if (a.up != null) { circle.Width = circle.Height = 24; circle.CornerRadius = new CornerRadius(12); g.Margin = new Thickness(18, 0, 0, 0); }
            if (!string.IsNullOrEmpty(color)) circle.Background = new SolidColorBrush(ToColor(color, "#0A84FF"));
            else circle.SetResourceReference(Border.BackgroundProperty, "Accent");
            var ci = Ico(Glyphs.Get(Menus.IconOf(a), null), a.up != null ? 13 : 15, Brushes.White);
            ci.HorizontalAlignment = HorizontalAlignment.Center;
            ci.VerticalAlignment = VerticalAlignment.Center;
            circle.Child = ci;
            g.Children.Add(circle);
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            t.Children.Add(new TextBlock { Text = a.name ?? "(unnamed)", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            t.Children.Add(new TextBlock { Text = TypeLabel(a), FontSize = 11.5, Foreground = P("Faint"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            return g;
        }

        static string TypeLabel(ActionDef a)
        {
            string t = (a.type ?? "").ToLowerInvariant();
            string what = a.match != null && a.match.Count > 0 ? string.Join(", ", a.match) : a.up != null ? "" : "anything";
            if (Menus.IsMenu(a)) { int n = a.sub == null ? 0 : a.sub.Count; return "Opens " + n + (n == 1 ? " tile" : " tiles"); }
            string l = TypeLabel(a, t, what);
            return what.Length == 0 && l.EndsWith(" · ") ? l.Substring(0, l.Length - 3) : l;
        }

        static string TypeLabel(ActionDef a, string t, string what)
        {
            switch (t)
            {
                case "copy": return "Copy (robocopy) · " + what;
                case "move": return "Move (robocopy) · " + what;
                case "run": return (string.IsNullOrEmpty(a.exe) ? "Run" : a.exe) + (a.perFile ? " per file" : "") + " · " + what;
                case "launch": return "Open with " + (string.IsNullOrEmpty(a.exe) ? "a program" : a.exe) + " · " + what;
                case "copypath": return "Copy path · " + what;
                case "savetext": return "Save text";
                case "saveimage": return "Save picture";
                case "openurl": return "Open link";
                case "openfolder": return "Open folder";
            }
            return t;
        }

        void BuildEditor(StackPanel host, ActionDef a, Action refresh, Action rebuild)
        {
            loading = true;
            stacked = true;
            var c = Card(host);
            Row(c, "Name", null, Field(a.name, 240, v => { a.name = v; refresh(); }));
            var iconRow = new StackPanel { Orientation = Orientation.Horizontal };
            var preview = new ContentControl { Width = 30, VerticalAlignment = VerticalAlignment.Center, Content = Ico(Glyphs.Get(a.icon, null), 18, P("Text")) };
            iconRow.Children.Add(preview);
            iconRow.Children.Add(Field(a.icon, 140, v => { a.icon = v; preview.Content = Ico(Glyphs.Get(v, null), 18, P("Text")); refresh(); }));
            Row(c, "Icon", "copy, move, folder, zip, backup, image, video, movie, music, download, convert, link, save, cloud, server, terminal, star…", iconRow);
            bool menu = Menus.IsMenu(a);
            var types = new[] { "copy", "move", "run", "launch", "copyPath", "saveText", "saveImage", "openUrl", "openFolder", "menu" };
            var typeNames = new[] { "Copy", "Move", "Run a program", "Open with a program", "Copy path", "Save text", "Save picture", "Open link", "Open folder", "Open more tiles" };
            var typeBox = new WrapPanel();
            string grp = "type" + (segN++);
            for (int k = 0; k < types.Length; k++)
            {
                string tv = types[k];
                var rb = new RadioButton { Content = typeNames[k], GroupName = grp, Style = (Style)res["RadioChip"], IsChecked = string.Equals(tv, a.type, StringComparison.OrdinalIgnoreCase) };
                rb.Click += delegate { bool was = Menus.IsMenu(a); a.type = tv; if (was != Menus.IsMenu(a)) rebuild(); else refresh(); Changed(); };
                typeBox.Children.Add(rb);
            }
            var menus = cfg.actions.Where(x => Menus.IsMenu(x) && x != a).ToList();
            if (!menu && menus.Count > 0)
            {
                var inBox = new WrapPanel();
                string ig = "in" + (segN++);
                foreach (var m0 in new ActionDef[] { null }.Concat(menus))
                {
                    var m = m0;
                    var rb = new RadioButton { Content = m == null ? "None" : m.name ?? "(unnamed)", GroupName = ig, Style = (Style)res["RadioChip"], IsChecked = a.up == m };
                    rb.Click += delegate { Menus.PutIn(cfg.actions, a, m); rebuild(); Changed(); };
                    inBox.Children.Add(rb);
                }
                Row(c, "Inside", null, inBox);
            }
            Row(c, "Does", "Copy and Move use robocopy. Run waits and shows progress; Open with a program just starts it.", typeBox);
            Row(c, "Shows for", "image, video, audio, archive, document, folder, file, any, text, url, ytdlp, fileurl, magnet or .ext, comma-separated",
                Field(a.match == null ? "" : string.Join(", ", a.match), 240, v =>
                {
                    a.match = v.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                    refresh();
                }));
            string on = string.IsNullOrEmpty(a.on) ? "both" : a.on.ToLowerInvariant();
            Row(c, "When", null, Seg(new[] { "Both", "Dragging", "Copying" }, new[] { "both", "drag", "clipboard" }, on, v => a.on = v == "both" ? null : v));

            if (!menu)
            {
                Caption("Where & how", host);
                c = Card(host);
                Row(c, "Folder", "Destination, or where outputs go (empty = next to the file)", FolderBox(a.dest, v => a.dest = v, 230));
                Row(c, "Program", "7z, ffmpeg, yt-dlp or a full path (for “run”)", Field(a.exe, 230, v => { a.exe = v; refresh(); }));
                var args = new TextBox { Text = a.args ?? "", AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 58, VerticalContentAlignment = VerticalAlignment.Top,
                                         FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
                args.TextChanged += delegate { if (loading) return; a.args = args.Text; Changed(); };
                WideRow(c, "Arguments", "{file} {files} {out:.jpg} {url} {dest} {date} {computer} … ({file}, {files}, {out:…}, {url} come quoted)", args);
                Row(c, "Run once per file", null, Toggle(a.perFile, v => { a.perFile = v; refresh(); }));
                Row(c, "Ask where to put it", "Each time: choose a folder (or the file name, for an {out:…} result)", Toggle(a.ask, v => { a.ask = v; refresh(); }));
                Row(c, "Output name", "Used by {out:…}. Default {stem} per file, {first} for a batch", Field(a.outName, 230, v => a.outName = string.IsNullOrWhiteSpace(v) ? null : v));
                Row(c, "Show a console window", "Instead of the progress ring", Toggle(a.showWindow, v => a.showWindow = v));
            }

            Caption("Look", host);
            c = Card(host);
            Row(c, "Subtitle", "Small line under the name (empty = automatic)", Field(a.hint, 230, v => a.hint = string.IsNullOrWhiteSpace(v) ? null : v));
            var colRow = new StackPanel { Orientation = Orientation.Horizontal };
            var sw = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
            Action paint = delegate
            {
                if (string.IsNullOrEmpty(Menus.ColorOf(a))) sw.SetResourceReference(Border.BackgroundProperty, "Accent");
                else sw.Background = new SolidColorBrush(ToColor(Menus.ColorOf(a), "#0A84FF"));
            };
            paint();
            colRow.Children.Add(sw);
            colRow.Children.Add(Field(a.color, 110, v => { a.color = string.IsNullOrWhiteSpace(v) ? null : v.Trim(); paint(); refresh(); }));
            Row(c, "Color", a.up != null ? "#RRGGBB (empty = the menu's color)" : "#RRGGBB (empty = accent color)", colRow);
            stacked = false;
            loading = false;
        }

        // ---- quick toggles of your own --------------------------------------------------------------

        ToggleDef selToggle;
        readonly List<KeyValuePair<string, string>> swaps = new List<KeyValuePair<string, string>>();   // moved in the list since the last save

        void PageToggles()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel();
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Height = 470, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            left.Children.Add(new Border { Background = P("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Child = list });
            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            left.Children.Add(bar);
            grid.Children.Add(left);
            var editor = new StackPanel();
            Grid.SetColumn(editor, 2);
            grid.Children.Add(editor);
            pageHost.Children.Add(grid);

            var isl = cfg.island;
            bool filling = false;
            Action fill = delegate
            {
                filling = true;
                if (selToggle == null || !isl.toggles.Contains(selToggle)) selToggle = isl.toggles.FirstOrDefault();
                list.Items.Clear();
                foreach (var t in isl.toggles) list.Items.Add(ToggleItem(t));
                list.SelectedIndex = isl.toggles.IndexOf(selToggle);
                filling = false;
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            };
            Action edit = delegate
            {
                editor.Children.Clear();
                if (selToggle != null) BuildToggle(editor, selToggle, fill);
            };
            list.SelectionChanged += delegate
            {
                if (filling || list.SelectedIndex < 0 || isl.toggles[list.SelectedIndex] == selToggle) return;
                selToggle = isl.toggles[list.SelectedIndex];
                edit();
            };
            bar.Children.Add(Btn("Add", true, delegate
            {
                var t = new ToggleDef { id = Toggles.NewId(isl.toggles), name = "New toggle", icon = "power" };
                isl.toggles.Add(t);
                isl.quick.Add(Toggles.Key(t));
                selToggle = t; fill(); edit(); Changed();
            }));
            bar.Children.Add(Btn("Delete", false, delegate
            {
                if (selToggle == null) return;
                int at = isl.toggles.IndexOf(selToggle);
                isl.toggles.RemoveAt(at);
                isl.quick.Remove(Toggles.Key(selToggle));
                selToggle = isl.toggles.Count > 0 ? isl.toggles[Math.Min(at, isl.toggles.Count - 1)] : null;
                fill(); edit(); Changed();
            }));
            Action<int> move = dir =>
            {
                int a = isl.toggles.IndexOf(selToggle), b = a + dir;
                if (a < 0 || b < 0 || b >= isl.toggles.Count) return;
                var other = isl.toggles[b];
                isl.toggles[b] = selToggle; isl.toggles[a] = other;
                swaps.Add(new KeyValuePair<string, string>(selToggle.id, other.id));
                fill(); Changed();
            };
            bar.Children.Add(Btn("\u2191", false, delegate { move(-1); }));
            bar.Children.Add(Btn("\u2193", false, delegate { move(1); }));
            fill();
            edit();
        }

        UIElement ToggleItem(ToggleDef t)
        {
            var g = new DockPanel();
            var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 10, 0) };
            bool shown = cfg.island.quick.Contains(Toggles.Key(t));
            if (shown) circle.SetResourceReference(Border.BackgroundProperty, "Accent"); else circle.Background = P("TrackOff");
            var ic = Ico(Glyphs.Get(t.icon, "power"), 15, Brushes.White);
            ic.HorizontalAlignment = HorizontalAlignment.Center; ic.VerticalAlignment = VerticalAlignment.Center;
            circle.Child = ic;
            g.Children.Add(circle);
            g.Children.Add(new TextBlock { Text = t.name.Length > 0 ? t.name : "(unnamed)", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            return g;
        }

        void BuildToggle(StackPanel host, ToggleDef t, Action refresh)
        {
            loading = true;
            stacked = true;
            Func<string, string> orNull = v => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            var c = Card(host);
            Row(c, "Name", null, Field(t.name, 240, v => { t.name = v; refresh(); }));
            var icons = new StackPanel { Orientation = Orientation.Horizontal };
            Action<string, string, bool, Action<string>> icon = (label, v, same, set) =>
            {
                icons.Children.Add(new TextBlock { Text = label, Foreground = P("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                icons.Children.Add(IconPicker(v, same, x => { set(x); refresh(); Changed(); }));
            };
            icon("On", t.icon, false, v => t.icon = v);
            icon("Off", t.iconOff, true, v => t.iconOff = v);
            Row(c, "Icon", null, icons);
            string key = Toggles.Key(t);
            Row(c, "Show in the island", null, Toggle(cfg.island.quick.Contains(key), v => { cfg.island.quick.Remove(key); if (v) cfg.island.quick.Add(key); refresh(); }));

            Caption("Commands", host);
            c = Card(host);
            Row(c, "Turn on", null, CommandBox(t.on, v => t.on = orNull(v)));
            Row(c, "Turn off", "Empty: every click runs Turn on", CommandBox(t.off, v => t.off = orNull(v)));
            Row(c, "Read the state", "Exit code 0 is on, 1 is off", CommandBox(t.state, v => t.state = orNull(v)));
            Row(c, "Or: on when it prints", null, Field(t.stateText, 240, v => t.stateText = orNull(v)));
            var check = new StackPanel { Orientation = Orientation.Horizontal };
            var says = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = P("Sub") };
            Button go = null;
            go = Btn("Check", false, delegate
            {
                if (t.state == null) { says.Text = "No command"; return; }
                go.IsEnabled = false; says.Text = "\u2026";
                var copy = new ToggleDef { state = t.state, stateText = t.stateText };
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string error;
                    int s = Toggles.Read(copy, out error);
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        go.IsEnabled = true;
                        says.Text = error != null ? char.ToUpperInvariant(error[0]) + error.Substring(1) : s < 0 ? "Not available" : s == 1 ? "On" + (t.textOn != null ? " \u00B7 " + t.textOn : "") : "Off" + (t.textOff != null ? " \u00B7 " + t.textOff : "");
                    });
                });
            });
            go.Margin = new Thickness(0, 0, 10, 0);
            check.Children.Add(go);
            check.Children.Add(says);
            Row(c, "State now", null, check);

            Caption("Labels", host);
            c = Card(host);
            Row(c, "When on", "Empty: on", Field(t.textOn, 240, v => t.textOn = orNull(v)));
            Row(c, "When off", "Empty: off", Field(t.textOff, 240, v => t.textOff = orNull(v)));
            stacked = false;
            loading = false;
        }

        /// <summary>A command line; Browse puts a program in and keeps the arguments.</summary>
        FrameworkElement CommandBox(string v, Action<string> set)
        {
            var dp = new DockPanel();
            var b = Btn("Browse\u2026", false, null);
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            var t = Field(v, double.NaN, set);
            t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            t.FontSize = 12;
            t.TextWrapping = TextWrapping.Wrap;   // the end of it matters most
            b.VerticalAlignment = VerticalAlignment.Top;
            b.Click += delegate
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe;*.bat;*.cmd;*.lnk|All files|*.*", CheckFileExists = true, DereferenceLinks = false };
                if (d.ShowDialog(this) != true) return;
                string exe, args;
                Toggles.Split(t.Text, out exe, out args);
                t.Text = "\"" + d.FileName + "\"" + (args.Length > 0 ? " " + args : "");
            };
            dp.Children.Add(b);
            dp.Children.Add(t);
            return dp;
        }

        /// <summary>A button with the icon; it opens all of them to pick from. <paramref name="same"/>: may be left empty (the same as the other one).</summary>
        FrameworkElement IconPicker(string cur, bool same, Action<string> set)
        {
            var btn = Btn("", false, null);
            btn.Margin = new Thickness(0, 0, 18, 0);
            Action<string> show = v => btn.Content = v == null ? (object)"Same" : Ico(Glyphs.Get(v, "power"), 18, null);
            show(string.IsNullOrEmpty(cur) ? (same ? null : "power") : cur);
            var popup = new Popup { PlacementTarget = btn, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
            btn.Click += delegate
            {
                var wrap = new WrapPanel { Width = 9 * 36 };
                Action<string, UIElement, double> cell = (v, content, width) =>
                {
                    var b = new Border { Width = width, Height = 36, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = v, Child = content };
                    b.MouseEnter += delegate { b.Background = P("ListHover"); };
                    b.MouseLeave += delegate { b.Background = Brushes.Transparent; };
                    b.MouseLeftButtonUp += delegate { popup.IsOpen = false; show(v); set(v); };
                    wrap.Children.Add(b);
                };
                if (same) cell(null, new TextBlock { Text = "Same", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 72);
                foreach (var n in VectorIcons.Data.Keys.Reverse())   // the ones made for toggles are the last in the file
                {
                    var i = Ico(n, 18, P("Text"));
                    i.HorizontalAlignment = HorizontalAlignment.Center; i.VerticalAlignment = VerticalAlignment.Center;
                    cell(n, i, 36);
                }
                var scroll = new ScrollViewer { Content = wrap, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var frame = new Border { Background = P("Popup"), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), BorderBrush = P("Sep"), BorderThickness = new Thickness(1), Child = scroll };
                TextElement.SetForeground(frame, P("Text"));
                popup.Child = frame;
                popup.IsOpen = true;
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(btn);
            sp.Children.Add(popup);
            return sp;
        }

        /// <summary>Another program offered a toggle (DropDeck.exe --add-toggle FILE).</summary>
        void OfferedToggle(string json)
        {
            try { selToggle = Toggles.Add(cfg.island, json); }
            catch (Exception ex) { Program.Log(ex); return; }
            loading = false;
            Changed();
            ShowPage("Quick toggles");
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        // ---- notifications & sounds ---------------------------------------------------------------

        void PageNotifications()
        {
            var i = cfg.island;
            Caption("Pop-ups in the island");
            var c = Card();
            Row(c, "Charger plugged in or out", null, Toggle(i.notifyPower, v => i.notifyPower = v));
            Row(c, "Battery low", "At 20 % and 10 %", Toggle(i.notifyBattery, v => i.notifyBattery = v));
            Row(c, "Sound output changed", "Headphones, speakers, monitor…", Toggle(i.notifyAudio, v => i.notifyAudio = v));
            Row(c, "Bluetooth device connected", "With its battery level when the device reports one", Toggle(i.notifyBluetooth, v => i.notifyBluetooth = v));
            Row(c, "Caps Lock and Num Lock", "Not over full-screen apps", Toggle(i.notifyLocks, v => i.notifyLocks = v));

            Caption("Sounds");
            c = Card();
            var so = cfg.sounds;
            Row(c, "Timer", null, SoundPicker(so.timer, "Alarm01.wav", true, v => so.timer = v));
            Row(c, "Alarm", null, SoundPicker(so.alarm, "Alarm02.wav", true, v => so.alarm = v));
            Row(c, "Calendar notification", "Plays once", SoundPicker(so.calendar, Clocks.DefaultCalendarSound(), false, v => so.calendar = v));
            Row(c, "Volume", null, SliderBox(0, 100, so.volume, 5, v => v.ToString("0") + "%", v => so.volume = (int)v));
            Row(c, "Keep ringing for", "Timers and alarms; the card stays until you stop it", SliderBox(5, 300, so.ringSeconds, 5, v => v.ToString("0") + " s", v => so.ringSeconds = (int)v));
        }

        // ---- alarms ----------------------------------------------------------------------------

        List<Alarm> alarmList;
        public static List<Alarm> PreviewAlarms = null;   // CI preview: never saved
        readonly DispatcherTimer alSaveT = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        bool alSaveHooked;

        void SaveAlarmsSoon()
        {
            if (PreviewAlarms != null) return;
            if (!alSaveHooked) { alSaveHooked = true; alSaveT.Tick += delegate { alSaveT.Stop(); try { AlarmStore.Save(alarmList); savedLabel.Text = "✓  Saved"; savedT.Stop(); savedT.Start(); } catch { } }; }
            alSaveT.Stop(); alSaveT.Start();
        }

        Alarm selAlarm;

        /// <summary>Same layout as Calendar: the list on the left, the selected one's editor on the right, Add / Delete below.</summary>
        void PageAlarms()
        {
            if (!alSaveT.IsEnabled) alarmList = PreviewAlarms ?? AlarmStore.Load();   // the island may have changed them
            var l = alarmList;
            Para("Alarms ring in the island with the sound chosen in Settings → Notifications. Five minutes before, the island counts down " +
                 "with Snooze and Dismiss. You can also add and change alarms in the island: click the time, then Alarm.");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel();
            var listCard = new Border { Background = P("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(6) };
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Height = 470, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            listCard.Child = list;
            left.Children.Add(listCard);
            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            left.Children.Add(bar);
            grid.Children.Add(left);
            var editor = new StackPanel();
            Grid.SetColumn(editor, 2);
            grid.Children.Add(editor);
            pageHost.Children.Add(grid);

            List<Alarm> order = new List<Alarm>();
            Alarm shown = null;
            Action fill = null;
            Action<Alarm> select = null;
            fill = delegate
            {
                order = l.OrderBy(x => x.time).ToList();
                list.Items.Clear();
                foreach (var x in order) list.Items.Add(AlarmItem(x));
                int i = selAlarm != null ? order.IndexOf(selAlarm) : -1;
                if (i < 0 && order.Count > 0) i = 0;
                if (i >= 0) { list.SelectedIndex = i; list.ScrollIntoView(list.Items[i]); }
            };
            select = a =>
            {
                editor.Children.Clear();
                shown = a;
                if (a == null) { Para("No alarms yet. Add one here, or in the island: click the time, then Alarm.", editor); return; }
                selAlarm = a;
                loading = true; stacked = true;
                Action refreshItem = delegate { int k = order.IndexOf(a); if (k >= 0) { list.Items[k] = AlarmItem(a); list.SelectedIndex = k; } };
                var c = Card(editor);
                var hint = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = P("Faint"), Text = "e.g. 7:30 or 0730" };
                var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
                timeRow.Children.Add(Field(a.time, 80, v =>
                {
                    int h, m;
                    if (!EventStore.ParseTime(v, out h, out m)) { hint.Text = "e.g. 7:30 or 0730"; return; }
                    a.Set(h, m); a.on = true; SaveAlarmsSoon(); fill();
                }));
                timeRow.Children.Add(hint);
                Row(c, "Time", null, timeRow);
                Row(c, "Name", "Optional: shows when it rings", Field(a.label ?? "", 260, v => { a.label = v.Trim(); refreshItem(); SaveAlarmsSoon(); }));
                Row(c, "Repeat", null, Seg(new[] { "Once", "Every day" }, new[] { "once", "daily" }, a.daily ? "daily" : "once", v => { a.daily = v == "daily"; refreshItem(); SaveAlarmsSoon(); }));
                Row(c, "On", null, Toggle(a.on, v => { a.on = v; refreshItem(); SaveAlarmsSoon(); }));
                stacked = false; loading = false;
            };
            list.SelectionChanged += delegate
            {
                if (list.SelectedIndex >= 0 && list.SelectedIndex < order.Count && order[list.SelectedIndex] != shown) select(order[list.SelectedIndex]);
            };
            bar.Children.Add(Btn("Add", true, delegate
            {
                var a = new Alarm();
                a.Set(DateTime.Now.AddHours(1).Hour, 0);
                l.Add(a);
                selAlarm = a;
                fill(); select(a); SaveAlarmsSoon();
            }));
            bar.Children.Add(Btn("Delete", false, delegate
            {
                if (selAlarm == null || !l.Contains(selAlarm)) return;
                int k = order.IndexOf(selAlarm);
                l.Remove(selAlarm);
                selAlarm = k + 1 < order.Count ? order[k + 1] : k > 0 ? order[k - 1] : null;
                fill(); select(selAlarm); SaveAlarmsSoon();
            }));
            fill();
            select(list.SelectedIndex >= 0 ? order[list.SelectedIndex] : null);
        }

        /// <summary>A list row in the same style as calendar events: a badge (the time), the name, and what it does.</summary>
        UIElement AlarmItem(Alarm a)
        {
            var g = new Grid { Opacity = a.on ? 1 : 0.5 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var badge = new Border { Width = 54, Height = 38, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left, Background = P("Ctrl") };
            var t = new TextBlock { Text = a.time, FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (a.on) t.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            badge.Child = t;
            g.Children.Add(badge);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = a.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = (a.daily ? "Every day" : "Once") + " · " + (a.on ? "on" : "off"), FontSize = 11.5, Foreground = P("Faint") });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            return g;
        }

        // ---- calendar --------------------------------------------------------------------------

        List<CalEvent> events;
        string selEvent;
        bool focusTitle;
        readonly DispatcherTimer evSaveT = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly DispatcherTimer reqT = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        public static List<CalEvent> PreviewEvents = null;   // CI preview: sample events, never saved
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        CultureInfo DateCulture()
        {
            try { return new CultureInfo(cfg.island.culture); } catch { return CultureInfo.InvariantCulture; }
        }

        List<CalEvent> Events()
        {
            if (events == null) events = PreviewEvents ?? EventStore.Load();
            return events;
        }

        void SaveEventsSoon()
        {
            if (PreviewEvents != null) return;
            evSaveT.Stop(); evSaveT.Start();
        }

        void SaveEventsNow()
        {
            evSaveT.Stop();
            if (events == null || PreviewEvents != null) return;
            try
            {
                EventStore.Save(events);
                savedLabel.Text = "✓  Saved";
                savedLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                savedT.Stop(); savedT.Start();
            }
            catch (Exception ex)
            {
                savedLabel.Text = "Couldn't save: " + ex.Message;
                savedLabel.Foreground = Br("#FF3B30");
            }
        }

        /// <summary>The island asks to show an event (or add one on a day) by leaving a small request file.</summary>
        void CheckRequest()
        {
            string req = EventStore.RequestPath;
            if (PreviewEvents != null || !File.Exists(req)) return;
            string[] p;
            try { p = File.ReadAllLines(req); File.Delete(req); } catch { return; }
            if (p.Length > 1 && p[0] == "toggle") { OfferedToggle(string.Join("\n", p.Skip(1).ToArray())); return; }
            if (p.Length == 0 || p[0] != "calendar") return;
            if (evSaveT.IsEnabled) SaveEventsNow();
            if (alSaveT.IsEnabled) { alSaveT.Stop(); try { AlarmStore.Save(alarmList); } catch { } }
            events = null;
            var l = Events();
            string id = p.Length > 1 ? p[1] : "";
            DateTime day;
            if (!(p.Length > 2 && EventStore.ParseDate(p[2], out day))) day = DateTime.Today;
            if (id == "*")
            {
                var f = EventStore.On(l, day).FirstOrDefault();
                if (f != null) selEvent = f.id;
            }
            else if (string.IsNullOrEmpty(id))
            {
                var e = new CalEvent { date = day.ToString("yyyy-MM-dd", Inv) };
                int h = day == DateTime.Today ? Math.Min(23, DateTime.Now.Hour + 1) : 9;
                e.time = h.ToString("00") + ":00";
                e.reminders.Add(15);
                l.Add(e);
                selEvent = e.id;
                focusTitle = true;
                SaveEventsSoon();
            }
            else selEvent = id;
            ShowPage("Calendar");
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void PageCalendar()
        {
            if (!evSaveT.IsEnabled && PreviewEvents == null) events = EventStore.Load();   // the island may have been used meanwhile
            var l = Events();
            Para("Events show as dots in the island's calendar (click the date in the opened island; click a day there to see or add its events). " +
                 "Every notification pops up in the island with a chime, where you can snooze it.");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel();
            var listCard = new Border { Background = P("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(6) };
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Height = 470, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            listCard.Child = list;
            left.Children.Add(listCard);
            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            left.Children.Add(bar);
            grid.Children.Add(left);
            var editor = new StackPanel();
            Grid.SetColumn(editor, 2);
            grid.Children.Add(editor);
            pageHost.Children.Add(grid);

            List<CalEvent> order = new List<CalEvent>();
            string shownId = null;
            Action fill = null;
            Action<string> select = null;
            fill = delegate
            {
                order = l.OrderBy(e => e.When).ToList();
                list.Items.Clear();
                foreach (var e in order) list.Items.Add(EventItem(e));
                int i = order.FindIndex(e => e.id == selEvent);
                if (i < 0 && order.Count > 0)
                {
                    i = order.FindIndex(e => e.Day >= DateTime.Today);
                    if (i < 0) i = order.Count - 1;
                }
                if (i >= 0) { list.SelectedIndex = i; list.ScrollIntoView(list.Items[i]); }
            };
            select = id =>
            {
                editor.Children.Clear();
                shownId = id;
                var ev = l.FirstOrDefault(x => x.id == id);
                if (ev == null) { Para("No events yet. Add one here, or click a day in the island's calendar and then + Event.", editor); return; }
                selEvent = id;
                BuildEventEditor(editor, ev,
                    delegate { int k = order.IndexOf(ev); if (k >= 0) { list.Items[k] = EventItem(ev); list.SelectedIndex = k; } },
                    delegate { fill(); },
                    delegate { select(ev.id); });
            };
            list.SelectionChanged += delegate
            {
                if (list.SelectedIndex >= 0 && list.SelectedIndex < order.Count && order[list.SelectedIndex].id != shownId) select(order[list.SelectedIndex].id);
            };
            bar.Children.Add(Btn("Add", true, delegate
            {
                var e = new CalEvent { time = Math.Min(23, DateTime.Now.Hour + 1).ToString("00") + ":00" };
                e.reminders.Add(15);
                l.Add(e);
                selEvent = e.id; focusTitle = true;
                fill(); select(e.id); SaveEventsSoon();
            }));
            bar.Children.Add(Btn("Delete", false, delegate
            {
                var e = l.FirstOrDefault(x => x.id == selEvent);
                if (e == null) return;
                int k = order.IndexOf(e);
                l.Remove(e);
                selEvent = k + 1 < order.Count ? order[k + 1].id : k > 0 ? order[k - 1].id : null;
                fill(); select(selEvent); SaveEventsSoon();
            }));
            bar.Children.Add(Btn("Delete past", false, delegate
            {
                int n = l.RemoveAll(x => x.Day != DateTime.MinValue && x.Day < DateTime.Today);
                if (n == 0) return;
                selEvent = null; fill(); select(order.Count > 0 ? order[Math.Max(0, list.SelectedIndex)].id : null); SaveEventsSoon();
            }));
            fill();
            select(list.SelectedIndex >= 0 ? order[list.SelectedIndex].id : null);
        }

        UIElement EventItem(CalEvent e)
        {
            var ci = DateCulture();
            bool past = e.Day != DateTime.MinValue && e.Day < DateTime.Today;
            var g = new Grid { Opacity = past ? 0.5 : 1 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var badge = new Border { Width = 36, Height = 38, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left, Background = P("Ctrl") };
            var bs = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var mon = new TextBlock { Text = e.Day == DateTime.MinValue ? "?" : e.Day.ToString("MMM", ci).ToUpper(ci).TrimEnd('.'), FontSize = 9.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            mon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            bs.Children.Add(mon);
            bs.Children.Add(new TextBlock { Text = e.Day == DateTime.MinValue ? "" : e.Day.Day.ToString(), FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) });
            badge.Child = bs;
            g.Children.Add(badge);
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            t.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(e.title) ? "(untitled)" : e.title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string sub = (e.Day == DateTime.MinValue ? "" : e.Day.ToString("ddd", ci) + " · ") + (e.AllDay ? "all day" : e.time);
            if (e.reminders.Count > 0) sub += " · " + e.reminders.Count + (e.reminders.Count == 1 ? " notification" : " notifications");
            t.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = P("Faint"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            return g;
        }

        void BuildEventEditor(StackPanel host, CalEvent e, Action refreshItem, Action refill, Action rebuild)
        {
            loading = true;
            stacked = true;
            var ci = DateCulture();
            var c = Card(host);
            var title = Field(e.title, 260, v => { e.title = v; refreshItem(); SaveEventsSoon(); });
            if (focusTitle) { focusTitle = false; title.Loaded += delegate { title.Focus(); title.SelectAll(); }; }
            Row(c, "Title", null, title);

            var dateHint = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = P("Faint") };
            Action showDay = delegate { dateHint.Text = e.Day == DateTime.MinValue ? "" : e.Day.ToString("dddd, d MMMM yyyy", ci); };
            showDay();
            var dateRow = new StackPanel { Orientation = Orientation.Horizontal };
            dateRow.Children.Add(Field(e.date, 120, v =>
            {
                DateTime d;
                if (EventStore.ParseDate(v, out d)) { e.date = d.ToString("yyyy-MM-dd", Inv); showDay(); refill(); SaveEventsSoon(); }
                else dateHint.Text = "e.g. 2026-12-24 or 24.12.2026";
            }));
            dateRow.Children.Add(dateHint);
            Row(c, "Date", null, dateRow);

            var timeHint = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = P("Faint"), Text = "Empty = all day" };
            var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
            timeRow.Children.Add(Field(e.time, 80, v =>
            {
                int h, m;
                if (string.IsNullOrWhiteSpace(v)) { e.time = ""; timeHint.Text = "All day · notifications count from 9:00"; }
                else if (EventStore.ParseTime(v, out h, out m)) { e.time = h.ToString("00") + ":" + m.ToString("00"); timeHint.Text = "Empty = all day"; }
                else { timeHint.Text = "e.g. 14:30"; return; }
                refill(); SaveEventsSoon();
            }));
            timeRow.Children.Add(timeHint);
            Row(c, "Time", null, timeRow);

            var notes = new TextBox { Text = e.notes ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 58, VerticalContentAlignment = VerticalAlignment.Top };
            notes.TextChanged += delegate { if (loading) return; e.notes = notes.Text; SaveEventsSoon(); };
            WideRow(c, "Notes", null, notes);

            Caption("Notifications", host);
            c = Card(host);
            if (e.reminders.Count == 0) Para("None yet. Add as many as you like below.", c);
            foreach (var m0 in e.reminders.Distinct().OrderByDescending(x => x).ToList())
            {
                int m = m0;
                string at = "";
                if (e.Day != DateTime.MinValue)
                {
                    var when = e.RemindBase.AddMinutes(-m);
                    at = when.ToString("ddd d MMM, HH:mm", ci) + (when < DateTime.Now ? " · passed" : "");
                }
                var rm = Btn("Remove", false, delegate { e.reminders.RemoveAll(x => x == m); refreshItem(); SaveEventsSoon(); rebuild(); });
                rm.HorizontalAlignment = HorizontalAlignment.Left;
                Row(c, EventStore.RemindLabel(m), at, rm);
            }
            int[] presets = { 0, 5, 10, 15, 30, 60, 120, 1440, 2880, 10080 };
            string[] names = { "At the start", "5 min", "10 min", "15 min", "30 min", "1 h", "2 h", "1 day", "2 days", "1 week" };
            var chips = new WrapPanel();
            for (int k = 0; k < presets.Length; k++)
            {
                int m = presets[k];
                if (e.reminders.Contains(m)) continue;
                chips.Children.Add(Btn(names[k], false, delegate { e.reminders.Add(m); refreshItem(); SaveEventsSoon(); rebuild(); }));
            }
            WideRow(c, "Add a notification", "Before the start (all-day events: before 9:00 that day)", chips);
            var custom = new StackPanel { Orientation = Orientation.Horizontal };
            var num = new TextBox { Width = 64, Text = "45", Margin = new Thickness(0, 0, 8, 0) };
            string unit = "1";
            custom.Children.Add(num);
            custom.Children.Add(Seg(new[] { "min", "hours", "days" }, new[] { "1", "60", "1440" }, unit, v => unit = v));
            var addBtn = Btn("Add", true, delegate
            {
                int n;
                if (!int.TryParse(num.Text.Trim(), out n) || n < 0) return;
                int m = n * int.Parse(unit);
                if (!e.reminders.Contains(m)) e.reminders.Add(m);
                refreshItem(); SaveEventsSoon(); rebuild();
            });
            addBtn.Margin = new Thickness(8, 0, 0, 0);
            custom.Children.Add(addBtn);
            Row(c, "Custom", "How long before", custom);
            stacked = false;
            loading = false;
        }

        void PageTools()
        {
            Caption("Programs");
            var c = Card();
            foreach (var t in new[] { new[] { "7z", "7-Zip", "winget install 7zip.7zip" }, new[] { "ffmpeg", "ffmpeg", "winget install Gyan.FFmpeg" }, new[] { "yt-dlp", "yt-dlp", "winget install yt-dlp.yt-dlp" }, new[] { "aria2c", "aria2", "winget install aria2.aria2" }, new[] { "mpc-hc", "MPC-HC", "winget install clsid2.mpc-hc" } })
            {
                string key = t[0], install = t[2];
                var status = new TextBlock { FontSize = 11.5, Foreground = P("Faint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                Action check = delegate
                {
                    try { status.Text = "Using " + Tools.Resolve(key, cfg); status.Foreground = P("Faint"); }
                    catch { status.Text = "Not found: " + install + " (or choose the .exe)"; status.Foreground = Br("#FF3B30"); }
                };
                string cur;
                cfg.tools.TryGetValue(key, out cur);
                var box = FileBox(cur, v => { cfg.tools[key] = v.Trim(); check(); }, 260);
                var left = new StackPanel();
                left.Children.Add(new TextBlock { Text = t[1], FontSize = 13.5 });
                left.Children.Add(status);
                RowCustom(c, left, box);
                check();
            }

            Caption("Copying");
            c = Card();
            WideRow(c, "Extra robocopy options", "Added to every copy/move", Field(cfg.robocopyFlags, double.NaN, v => cfg.robocopyFlags = v));

            Caption("Video (MP4)");
            c = Card();
            var vStatus = new TextBlock { Foreground = P("Faint"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MaxWidth = 440 };
            Action showVideo = delegate
            {
                string ff;
                try { ff = Tools.Resolve("ffmpeg", cfg); } catch (Exception ex) { vStatus.Text = ex.Message; return; }
                string codec = VideoEncoders.Codec(cfg);
                var r = VideoProbe.Peek(ff, codec);
                vStatus.Text = r != null ? VideoProbe.Describe(r, codec, cfg.video.cpuOnly)
                             : cfg.video.cpuOnly ? "Using the CPU (" + VideoEncoders.Cpu(codec).Encoder + ")"
                             : "Not checked yet: DropDeck tests the graphics card the first time you make an MP4, or now with Check now.";
            };
            Row(c, "Codec", "HEVC: about half the size at the same quality. H.264: plays on everything, older TVs and phones too.",
                Seg(new[] { "HEVC (H.265)", "H.264" }, new[] { "hevc", "h264" }, cfg.video.codec, v => { cfg.video.codec = v; showVideo(); }));
            Row(c, "Encode on the CPU only", "Off: the graphics card encodes and decodes when it can (Intel Quick Sync, NVIDIA or AMD, found by itself), with the CPU as the fallback. On: always the CPU, slower.",
                Toggle(cfg.video.cpuOnly, v => { cfg.video.cpuOnly = v; showVideo(); }));
            var vRow = new StackPanel { Orientation = Orientation.Horizontal };
            Button vBtn = null;
            vBtn = Btn("Check now", false, delegate
            {
                string ff;
                try { ff = Tools.Resolve("ffmpeg", cfg); } catch (Exception ex) { vStatus.Text = ex.Message; return; }
                string codec = VideoEncoders.Codec(cfg);
                vBtn.IsEnabled = false;
                vStatus.Text = "Testing the graphics card…";
                var th = new System.Threading.Thread(() =>
                {
                    VideoProbe.Forget();
                    try { VideoProbe.Get(ff, codec, false, null); } catch { }
                    Dispatcher.BeginInvoke(new Action(() => { vBtn.IsEnabled = true; showVideo(); }));
                }) { IsBackground = true };
                th.Start();
            });
            vBtn.Margin = new Thickness(0);
            vRow.Children.Add(vBtn);
            vRow.Children.Add(vStatus);
            WideRow(c, "What this PC uses", "Tested with a tiny encode, then remembered; tested again when ffmpeg updates or a graphics card encode fails.", vRow);
            showVideo();

            Caption("Video links (yt-dlp)");
            c = Card();
            int known = 0;
            try { known = YtdlpSites.Count; } catch { }
            Para(known + " supported sites are recognized from yt-dlp's own list.", c);
            Row(c, "Download through aria2", "Faster, many connections per file. Needs aria2 (above).", Toggle(cfg.ytdlp.useAria2, v => cfg.ytdlp.useAria2 = v));
            var upd = new StackPanel { Orientation = Orientation.Horizontal };
            var updStatus = new TextBlock { Foreground = P("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };
            Button updBtn = null;
            updBtn = Btn("Update yt-dlp", false, delegate
            {
                string exe;
                try { exe = Tools.Resolve("yt-dlp", cfg); } catch (Exception ex) { updStatus.Text = ex.Message; return; }
                updBtn.IsEnabled = false;
                updStatus.Text = "Updating…";
                var th = new System.Threading.Thread(() =>
                {
                    string result;
                    try
                    {
                        var psi = new ProcessStartInfo(exe, "-U") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        using (var pr = Process.Start(psi))
                        {
                            string o = pr.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
                            pr.WaitForExit();
                            var lines = o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            result = lines.Length > 0 ? lines[lines.Length - 1].Trim() : "Done";
                        }
                    }
                    catch (Exception ex) { result = ex.Message; }
                    Dispatcher.BeginInvoke(new Action(() => { updStatus.Text = result; updBtn.IsEnabled = true; }));
                }) { IsBackground = true };
                th.Start();
            });
            updBtn.Margin = new Thickness(0);
            upd.Children.Add(updBtn);
            upd.Children.Add(updStatus);
            WideRow(c, "Keep yt-dlp current", "Sites change often; if YouTube shows \u201Cn challenge\u201D warnings or fails, update first.", upd);
            WideRow(c, "Always offer downloads for", "Sites, comma-separated, e.g. example.com",
                Field(string.Join(", ", cfg.ytdlp.extraDomains), double.NaN, v => cfg.ytdlp.extraDomains = SplitList(v)));
            WideRow(c, "Never offer downloads for", "e.g. x.com if tweet links get annoying",
                Field(string.Join(", ", cfg.ytdlp.excludeDomains), double.NaN, v => cfg.ytdlp.excludeDomains = SplitList(v)));

            Caption("Files");
            var bar = new WrapPanel();
            bar.Children.Add(Btn("Open settings file", false, delegate { Try(() => Process.Start("notepad.exe", "\"" + path + "\"")); }));
            bar.Children.Add(Btn("Open logs folder", false, delegate
            {
                Try(() => Process.Start("explorer.exe", "\"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DropDeck", "logs") + "\""));
            }));
            bar.Children.Add(Btn("Restore defaults…", false, delegate
            {
                if (MessageBox.Show(this, "Replace all settings, including your actions, with the defaults?", "DropDeck", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                cfg = Config.Parse(Config.DefaultJson());
                Save();
                ApplyLook();
                ShowPage("General");
            }));
            pageHost.Children.Add(bar);
        }

        void PageAbout()
        {
            // header: logo, name, version
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 22) };
            var logo = new Border { Width = 64, Height = 34, CornerRadius = new CornerRadius(17), Background = Br("#0A0A0C"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 10, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, "Accent");
            logo.Child = dot;
            head.Children.Add(logo);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = "DropDeck", FontSize = 22, FontWeight = FontWeights.SemiBold });
            string built = "";
            try { built = " · built " + File.GetLastWriteTime(System.Reflection.Assembly.GetEntryAssembly().Location).ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-GB")); } catch { }
            names.Children.Add(new TextBlock { Text = "Version " + BuildInfo.Version + " (" + Updater.CommitShort + ")" + built, Foreground = P("Sub") });
            head.Children.Add(names);
            pageHost.Children.Add(head);

            Caption("Updates");
            var c = Card();
            var status = new TextBlock { Foreground = P("Sub"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            Button check = null, install = null;
            UpdateInfo found = null;
            Action<string, bool> say = (t, bad) => { status.Text = t; status.Foreground = bad ? Br("#FF453A") : P("Sub"); };
            install = Btn("Update now", true, delegate
            {
                if (found == null) return;
                install.IsEnabled = false; check.IsEnabled = false;
                var th = new System.Threading.Thread(() =>
                {
                    try
                    {
                        Updater.Install(found, t => Dispatcher.BeginInvoke(new Action(() => say(t, false))));
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { Process.Start(System.Reflection.Assembly.GetEntryAssembly().Location, "--settings --after " + Process.GetCurrentProcess().Id); } catch { }
                            Close();
                        }));
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke(new Action(() => { say("Update failed: " + ex.Message, true); install.IsEnabled = true; check.IsEnabled = true; }));
                    }
                }) { IsBackground = false };   // finishes (and starts DropDeck again) even if this window gets closed
                th.Start();
            });
            install.Visibility = Visibility.Collapsed;
            check = Btn("Check for updates", false, delegate
            {
                check.IsEnabled = false;
                say("Checking…", false);
                var th = new System.Threading.Thread(() =>
                {
                    try
                    {
                        var u = Updater.Check();
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            found = u;
                            check.IsEnabled = true;
                            if (u.IsNewer) { say("Version " + u.Latest + " is available.", false); install.Visibility = Visibility.Visible; }
                            else say("You're up to date (latest is " + u.Latest + ").", false);
                        }));
                    }
                    catch (Exception ex) { Dispatcher.BeginInvoke(new Action(() => { say(ex.Message, true); check.IsEnabled = true; })); }
                }) { IsBackground = true };
                th.Start();
            });
            check.Margin = new Thickness(0, 0, 8, 0);
            install.Margin = new Thickness(0);
            bar.Children.Add(check);
            bar.Children.Add(install);
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = "DropDeck " + BuildInfo.Version, FontSize = 13.5 });
            left.Children.Add(status);
            RowCustom(c, left, bar);
            Row(c, "Check automatically", "When DropDeck starts and once a day; the island tells you when there's a new version", Toggle(cfg.autoUpdateCheck, v => cfg.autoUpdateCheck = v));

            Caption("Links");
            var links = new WrapPanel();
            links.Children.Add(LinkBtn("GitHub repository", Updater.RepoUrl));
            links.Children.Add(LinkBtn("All releases", Updater.ReleasesUrl));
            links.Children.Add(LinkBtn("Changes", Updater.RepoUrl + "/commits/main"));
            pageHost.Children.Add(links);

            Caption("Credits");
            c = Card();
            Para("Icons: Lucide (lucide.dev), ISC license. Video sites: yt-dlp's extractor list (Unlicense). Downloads and conversions use yt-dlp, aria2, ffmpeg, 7-Zip and robocopy, which you install separately.", c);
        }

        Button LinkBtn(string text, string url)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Ico("external-link", 14, null);
            ic.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(ic);
            row.Children.Add(new TextBlock { Text = text });
            var b = Btn("", false, delegate { Try(() => Process.Start(url)); });
            b.Content = row;
            b.ToolTip = url;
            return b;
        }

        static List<string> SplitList(string v)
        {
            return v.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        static void Try(Action a) { try { a(); } catch { } }

        // ---- building blocks -----------------------------------------------------------------

        static SolidColorBrush Br(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        static Color ToColor(string s, string fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(s) ? fallback : s.Trim()); }
            catch { return (Color)ColorConverter.ConvertFromString(fallback); }
        }

        void Caption(string s) { Caption(s, pageHost); }

        void Caption(string s, Panel host)
        {
            host.Children.Add(new TextBlock { Text = s.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = P("Faint"), Margin = new Thickness(14, 4, 0, 6) });
        }

        void Para(string s) { Para(s, pageHost); }

        void Para(string s, Panel host)
        {
            host.Children.Add(new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Foreground = P("Sub"), Margin = new Thickness(2, 0, 0, 14) });
        }

        StackPanel Card() { return Card(pageHost); }

        StackPanel Card(Panel host)
        {
            var sp = new StackPanel();
            host.Children.Add(new Border { Background = P("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 2, 16, 2), Margin = new Thickness(0, 0, 0, 20), Child = sp });
            return sp;
        }

        void Divider(StackPanel card)
        {
            if (card.Children.Count > 0) card.Children.Add(new Border { Height = 1, Background = P("Sep") });
        }

        void Row(StackPanel card, string label, string hint, UIElement control)
        {
            var fe0 = control as FrameworkElement;
            if (stacked && fe0 != null && !(control is CheckBox))
            {
                if (!(fe0 is Border) && !(fe0 is StackPanel)) { fe0.Width = double.NaN; fe0.HorizontalAlignment = HorizontalAlignment.Stretch; }
                else fe0.HorizontalAlignment = HorizontalAlignment.Left;
                WideRow(card, label, hint, fe0);
                return;
            }
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = label, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
            if (hint != null) left.Children.Add(new TextBlock { Text = hint, FontSize = 11.5, Foreground = P("Faint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            RowCustom(card, left, control);
        }

        void RowCustom(StackPanel card, FrameworkElement left, UIElement control)
        {
            Divider(card);
            var g = new Grid { MinHeight = 44, Margin = new Thickness(0, 9, 0, 9) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            left.Margin = new Thickness(0, 0, 18, 0);
            left.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(left);
            var fe = control as FrameworkElement;
            if (fe != null)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(fe, 1);
                g.Children.Add(fe);
            }
            card.Children.Add(g);
        }

        void WideRow(StackPanel card, string label, string hint, FrameworkElement control)
        {
            Divider(card);
            var sp = new StackPanel { Margin = new Thickness(0, 11, 0, 12) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13.5 });
            if (hint != null) sp.Children.Add(new TextBlock { Text = hint, FontSize = 11.5, Foreground = P("Faint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
            else control.Margin = new Thickness(0, 8, 0, 0);
            sp.Children.Add(control);
            card.Children.Add(sp);
        }

        CheckBox Toggle(bool v, Action<bool> set)
        {
            var c = new CheckBox { IsChecked = v, Style = (Style)res["Toggle"] };
            c.Click += delegate { set(c.IsChecked == true); Changed(); };
            return c;
        }

        CheckBox ToggleDirect(bool v, Action<bool> set)
        {
            var c = new CheckBox { IsChecked = v, Style = (Style)res["Toggle"] };
            c.Click += delegate { set(c.IsChecked == true); };
            return c;
        }

        FrameworkElement Seg(string[] labels, string[] values, string cur, Action<string> set)
        {
            var b = new Border { Background = P("Ctrl"), CornerRadius = new CornerRadius(8), Padding = new Thickness(1) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            string group = "seg" + (segN++);
            for (int i = 0; i < labels.Length; i++)
            {
                string val = values[i];
                var rb = new RadioButton { Content = labels[i], GroupName = group, Style = (Style)res["Seg"], IsChecked = string.Equals(val, cur, StringComparison.OrdinalIgnoreCase) };
                rb.Click += delegate { set(val); Changed(); };
                sp.Children.Add(rb);
            }
            b.Child = sp;
            return b;
        }

        FrameworkElement SliderBox(double min, double max, double val, double step, Func<double, string> fmt, Action<double> set)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var s = new Slider { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, val)), Width = 210, TickFrequency = step,
                                 IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = fmt(s.Value), Width = 58, TextAlignment = TextAlignment.Right, Foreground = P("Sub"), VerticalAlignment = VerticalAlignment.Center };
            s.ValueChanged += delegate
            {
                t.Text = fmt(s.Value);
                if (loading) return;
                set(s.Value);
                Changed();
            };
            sp.Children.Add(s);
            sp.Children.Add(t);
            return sp;
        }

        TextBox Field(string v, double width, Action<string> set)
        {
            var t = new TextBox { Text = v ?? "" };
            if (!double.IsNaN(width)) t.Width = width;
            t.TextChanged += delegate { if (loading) return; set(t.Text); Changed(); };
            return t;
        }

        FrameworkElement FolderBox(string v, Action<string> set, double width)
        {
            var dp = new DockPanel { Width = width + 96 };
            var b = Btn("Browse…", false, null);
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            var t = Field(v, double.NaN, set);
            b.Click += delegate
            {
                string start = null;
                try { start = DropDeck.Template.Expand(t.Text, DropDeck.Template.BaseVars(), null); } catch { }
                string p = FolderPicker.Pick(this, "Choose a folder", start);
                if (p != null) t.Text = p;
            };
            dp.Children.Add(b);
            dp.Children.Add(t);
            return dp;
        }

        FrameworkElement FileBox(string v, Action<string> set, double width)
        {
            var dp = new DockPanel { Width = width + 96 };
            var b = Btn("Browse…", false, null);
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            var t = Field(v, double.NaN, set);
            t.ToolTip = "Empty = find it automatically";
            b.Click += delegate
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
                if (d.ShowDialog(this) == true) t.Text = d.FileName;
            };
            dp.Children.Add(b);
            dp.Children.Add(t);
            return dp;
        }

        Button Btn(string text, bool primary, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
            if (primary) b.Style = (Style)res["Primary"];
            if (click != null) b.Click += click;
            return b;
        }

        /// <summary>A little screen with six spots: top/bottom × left/centre/right.</summary>
        FrameworkElement PositionPicker()
        {
            var screen = new Border { Width = 150, Height = 92, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), BorderBrush = P("Sub"), Background = P("Ctrl"), Padding = new Thickness(6) };
            var grid = new Grid();
            for (int r = 0; r < 2; r++) grid.RowDefinitions.Add(new RowDefinition());
            for (int k = 0; k < 3; k++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            string[,] vals = { { "top-left", "top", "top-right" }, { "bottom-left", "bottom", "bottom-right" } };
            string grp = "pos" + (segN++);
            for (int r = 0; r < 2; r++)
                for (int k = 0; k < 3; k++)
                {
                    string v = vals[r, k];
                    var rb = new RadioButton { GroupName = grp, Style = (Style)res["Spot"], IsChecked = cfg.position == v, ToolTip = v.Replace("-", " "),
                                               VerticalAlignment = r == 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                                               HorizontalAlignment = k == 0 ? HorizontalAlignment.Left : k == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Center };
                    rb.Click += delegate { cfg.position = v; Changed(); };
                    Grid.SetRow(rb, r); Grid.SetColumn(rb, k);
                    grid.Children.Add(rb);
                }
            screen.Child = grid;
            return screen;
        }

        FrameworkElement AccentPicker()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var presets = new[] { "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F", "#FF453A", "#FF9F0A", "#FFD60A", "#30D158", "#64D2FF", "#8E8E93" };
            var rings = new List<Border>();
            TextBox hex = null;
            Action mark = delegate
            {
                foreach (var r in rings) r.BorderBrush = string.Equals((string)r.Tag, cfg.accent, StringComparison.OrdinalIgnoreCase) ? P("Text") : Brushes.Transparent;
            };
            foreach (var p in presets)
            {
                string col = p;
                var ring = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 3, 0), Tag = col, Cursor = Cursors.Hand };
                ring.Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Br(col) };
                ring.MouseLeftButtonUp += delegate
                {
                    cfg.accent = col;
                    hex.Text = col;
                };
                rings.Add(ring);
                sp.Children.Add(ring);
            }
            hex = Field(cfg.accent, 84, v =>
            {
                cfg.accent = v.Trim();
                res["Accent"] = new SolidColorBrush(ToColor(cfg.accent, "#0A84FF"));
                mark();
            });
            hex.Margin = new Thickness(8, 0, 0, 0);
            sp.Children.Add(hex);
            mark();
            return sp;
        }

        // ---- styles ----------------------------------------------------------------------------

        const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <SolidColorBrush x:Key='Accent' Color='#0A84FF'/>

  <Style x:Key='Toggle' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='CheckBox'>
        <Grid Width='42' Height='26' Background='Transparent'>
          <Border x:Name='track' CornerRadius='13' Background='{DynamicResource TrackOff}'/>
          <Ellipse x:Name='thumb' Width='22' Height='22' Fill='White' HorizontalAlignment='Left' Margin='2,0,0,0'>
            <Ellipse.Effect><DropShadowEffect BlurRadius='4' ShadowDepth='1' Opacity='0.22'/></Ellipse.Effect>
          </Ellipse>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='track' Property='Background' Value='{DynamicResource Accent}'/>
            <Setter TargetName='thumb' Property='HorizontalAlignment' Value='Right'/>
            <Setter TargetName='thumb' Property='Margin' Value='0,0,2,0'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='Chip' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Margin' Value='0,0,6,6'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='CheckBox'>
        <Border x:Name='b' CornerRadius='14' Background='{DynamicResource Ctrl}' Padding='12,5'>
          <ContentPresenter x:Name='c' HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/>
            <Setter Property='Foreground' Value='White'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='RadioChip' TargetType='RadioButton'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Margin' Value='0,0,6,6'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RadioButton'>
        <Border x:Name='b' CornerRadius='14' Background='{DynamicResource Ctrl}' Padding='12,5'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/>
            <Setter Property='Foreground' Value='White'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='Blank' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10'/>
    <Setter Property='MinWidth' Value='10'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'>
          <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Style='{StaticResource Blank}'/></Track.DecreaseRepeatButton>
          <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Style='{StaticResource Blank}'/></Track.IncreaseRepeatButton>
          <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border CornerRadius='3' Margin='2,3' Background='{DynamicResource ScrollThumb}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
        </Track>
      </ControlTemplate>
    </Setter.Value></Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/>
        <Setter Property='MinWidth' Value='0'/>
        <Setter Property='Height' Value='10'/>
        <Setter Property='Template'><Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageLeftCommand}' Style='{StaticResource Blank}'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageRightCommand}' Style='{StaticResource Blank}'/></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border CornerRadius='3' Margin='3,2' Background='{DynamicResource ScrollThumb}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            </Track>
          </ControlTemplate>
        </Setter.Value></Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Spot' TargetType='RadioButton'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RadioButton'>
        <Grid Background='Transparent' Width='40' Height='34'>
          <Border x:Name='b' Width='30' Height='9' CornerRadius='4.5' Background='{DynamicResource TrackOff}' VerticalAlignment='{TemplateBinding VerticalAlignment}' HorizontalAlignment='{TemplateBinding HorizontalAlignment}'/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Faint}'/></Trigger>
          <Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='Seg' TargetType='RadioButton'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RadioButton'>
        <Border x:Name='b' CornerRadius='7' Background='Transparent' Padding='14,4' Margin='1'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource SegSel}'/>
            <Setter TargetName='b' Property='Effect'><Setter.Value><DropShadowEffect BlurRadius='3' ShadowDepth='0.5' Opacity='0.16'/></Setter.Value></Setter>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='Nav' TargetType='RadioButton'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RadioButton'>
        <Border x:Name='b' CornerRadius='8' Background='Transparent' Padding='10,7' Margin='0,1'>
          <ContentPresenter/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource NavHover}'/></Trigger>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/>
            <Setter Property='Foreground' Value='White'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style TargetType='Button'>
    <Setter Property='Background' Value='{DynamicResource Ctrl}'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Button'>
        <Border x:Name='b' CornerRadius='7' Background='{TemplateBinding Background}' Padding='14,6'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger>
          <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='Primary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='{DynamicResource Accent}'/>
    <Setter Property='Foreground' Value='White'/>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='{DynamicResource Field}'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Text}'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='MinHeight' Value='30'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='TextBox'>
        <Border x:Name='b' CornerRadius='7' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1.5'>
          <ScrollViewer x:Name='PART_ContentHost' Margin='7,3' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsKeyboardFocused' Value='True'>
            <Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource FieldFocus}'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style TargetType='ListBoxItem'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
        <Border x:Name='b' CornerRadius='8' Padding='8,6' Margin='0,1' Background='Transparent'><ContentPresenter/></Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource ListHover}'/></Trigger>
          <Trigger Property='IsSelected' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource ListSel}'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='SliderFill' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='{DynamicResource Accent}'/></ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderRest' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='{DynamicResource TrackOff}'/></ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderThumb' TargetType='Thumb'>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Thumb'>
        <Ellipse Width='20' Height='20' Fill='White' Stroke='#D1D1D6' StrokeThickness='0.5'>
          <Ellipse.Effect><DropShadowEffect BlurRadius='4' ShadowDepth='1' Opacity='0.22'/></Ellipse.Effect>
        </Ellipse>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='Slider'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Slider'>
        <Grid Height='24' Background='Transparent'>
          <Track x:Name='PART_Track'>
            <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Style='{StaticResource SliderFill}'/></Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Style='{StaticResource SliderRest}'/></Track.IncreaseRepeatButton>
            <Track.Thumb><Thumb Style='{StaticResource SliderThumb}'/></Track.Thumb>
          </Track>
        </Grid>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
    }

    /// <summary>The modern Windows folder picker (IFileOpenDialog with FOS_PICKFOLDERS).</summary>
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogCoClass { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr hwnd);
            void SetFileTypes(uint c, IntPtr specs);
            void SetFileTypeIndex(uint i);
            void GetFileTypeIndex(out uint i);
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr ppenum);
            void GetSelectedItems(out IntPtr ppsai);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attrs);
            void Compare(IShellItem psi, uint hint, out int order);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);

        public static string Pick(Window owner, string title, string start)
        {
            try
            {
                var dlg = (IFileOpenDialog)new FileOpenDialogCoClass();
                dlg.SetOptions(0x20 | 0x40 | 0x800);   // pick folders, file system only, path must exist
                dlg.SetTitle(title);
                if (!string.IsNullOrEmpty(start))
                {
                    try
                    {
                        string s = start;
                        while (!string.IsNullOrEmpty(s) && !Directory.Exists(s)) s = Path.GetDirectoryName(s);
                        if (!string.IsNullOrEmpty(s))
                        {
                            IShellItem si;
                            SHCreateItemFromParsingName(s, IntPtr.Zero, typeof(IShellItem).GUID, out si);
                            dlg.SetFolder(si);
                        }
                    }
                    catch { }
                }
                IntPtr h = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                if (dlg.Show(h) != 0) return null;
                IShellItem res;
                dlg.GetResult(out res);
                string p;
                res.GetDisplayName(0x80058000, out p);   // SIGDN_FILESYSPATH
                return p;
            }
            catch { return null; }
        }
    }
}
