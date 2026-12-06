using System;
using System.Collections.Generic;
using System.Diagnostics;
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
            shots.Add(new[] { "General", "dark-mica" });
            shots.Add(new[] { "General", "light-mica" });
            foreach (var shot in shots)
            {
                string p = shot[0];
                bool micaShot = shot[1].EndsWith("-mica");
                w.PreviewTheme(micaShot ? shot[1].Replace("-mica", "") : shot[1]);
                w.PreviewMica(micaShot);
                w.ShowPage(p);
                var root = w.DetachRoot();
                root.Measure(new Size(920, 1100));
                root.Arrange(new Rect(0, 0, 920, 1100));
                root.UpdateLayout();
                var bmp = new RenderTargetBitmap(1380, 1650, 144, 144, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(Path.Combine(outDir, "settings-" + p.ToLowerInvariant() + (shot[1] == "dark" ? "" : "-" + shot[1]) + ".png"))) enc.Save(f);
            }
        }
    }

    sealed class SettingsWindow : Window
    {
        public static readonly string[] Pages = { "General", "Island", "Clipboard", "Folders", "Actions", "Tools" };
        static readonly string[] PageGlyphs = { "settings", "monitor", "clipboard", "folder", "zap", "wrench" };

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
        int selAction;
        ActionDef undoAction; int undoIndex = -1;
        bool stacked;   // narrow editor column: labels above their fields

        public SettingsWindow(string path)
        {
            this.path = path;
            Title = App.SettingsTitle;
            Width = 920; Height = 680; MinWidth = 760; MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            LoadConfig();

            res = (ResourceDictionary)XamlReader.Parse(Xaml);
            root = new Grid { Resources = res };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            side = new Border { BorderThickness = new Thickness(0) };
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
            layer = new Border { CornerRadius = new CornerRadius(8, 0, 0, 0), BorderThickness = new Thickness(1, 1, 0, 0), Child = scroller };
            Grid.SetColumn(layer, 1);
            root.Children.Add(side);
            root.Children.Add(layer);
            Content = root;

            ApplyLook();
            saveT.Tick += delegate { saveT.Stop(); Save(); };
            savedT.Tick += delegate { savedT.Stop(); savedLabel.Text = "Changes apply instantly"; savedLabel.Foreground = P("Faint"); };
            ShowPage("General");
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (saveT.IsEnabled) { saveT.Stop(); Save(); }   // don't lose the last change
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

        static readonly string[] PalKeys = { "Bg", "Side", "SideBorder", "Card", "Text", "Sub", "Faint", "Sep", "Ctrl", "SegSel", "Field", "FieldFocus", "NavHover", "ListHover", "ListSel", "TrackOff", "ScrollThumb", "Popup", "Layer", "NavSel", "CardBorder" };
        static readonly string[] Light = { "#F3F3F3", "#F3F3F3", "#E5E5E5", "#FFFFFF", "#1C1C1E", "#5E5E63", "#8A8A8E", "#EBEBEB", "#FBFBFB", "#FFFFFF", "#FBFBFB", "#FFFFFF", "#0A000000", "#F5F5F5", "#EDEDED", "#D8D8DC", "#C2C2C6", "#FFFFFF", "#F9F9F9", "#0F000000", "#0F000000" };
        static readonly string[] Dark = { "#202020", "#202020", "#2B2B2B", "#2B2B2B", "#F4F4F6", "#B4B4B8", "#8E8E93", "#3A3A3A", "#353535", "#5A5A5E", "#2F2F2F", "#1F1F1F", "#0FFFFFFF", "#333333", "#3D3D3D", "#4A4A4E", "#5A5A5E", "#2C2C2C", "#272727", "#0FFFFFFF", "#12FFFFFF" };
        // Windows 11 Mica: the window shows the blurred wallpaper; surfaces are translucent layers on top (WinUI fill colours)
        static readonly string[] LightMica = { "#00000000", "#00000000", "#00000000", "#B3FFFFFF", "#1C1C1E", "#5E5E63", "#8A8A8E", "#0F000000", "#0C000000", "#FFFFFFFF", "#0C000000", "#FFFFFFFF", "#0A000000", "#0A000000", "#12000000", "#33000000", "#59000000", "#FFF9F9F9", "#80FFFFFF", "#0F000000", "#0F000000" };
        static readonly string[] DarkMica = { "#00000000", "#00000000", "#00000000", "#0DFFFFFF", "#F4F4F6", "#B4B4B8", "#8E8E93", "#15FFFFFF", "#0FFFFFFF", "#33FFFFFF", "#0FFFFFFF", "#B31C1C1C", "#0FFFFFFF", "#0FFFFFFF", "#17FFFFFF", "#33FFFFFF", "#45FFFFFF", "#FF2C2C2C", "#08FFFFFF", "#0FFFFFFF", "#12FFFFFF" };
        bool mica;
        Border layer;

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

        [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int L, R, T, B; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
        [DllImport("ntdll.dll")] static extern int RtlGetVersion(ref OSVERSIONINFO v);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OSVERSIONINFO { public int Size, Major, Minor, Build, Platform; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Csd; }

        static int WindowsBuild()
        {
            try { var v = new OSVERSIONINFO { Size = Marshal.SizeOf(typeof(OSVERSIONINFO)) }; RtlGetVersion(ref v); return v.Build; }
            catch { return 0; }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DarkTitleBar();
            if (WindowsBuild() >= 22621)
            {
                try
                {
                    IntPtr h = new WindowInteropHelper(this).Handle;
                    HwndSource.FromHwnd(h).CompositionTarget.BackgroundColor = Colors.Transparent;
                    var m = new MARGINS { L = -1, R = -1, T = -1, B = -1 };
                    DwmExtendFrameIntoClientArea(h, ref m);
                    int backdrop = 2;   // DWMSBT_MAINWINDOW: Mica
                    if (DwmSetWindowAttribute(h, 38, ref backdrop, 4) == 0)
                    {
                        mica = true;
                        ApplyLook();
                        ShowPage(page ?? "General");
                    }
                }
                catch { }
            }
        }

        /// <summary>CI preview: the Mica palette over a stand-in backdrop colour.</summary>
        public void PreviewMica(bool on)
        {
            mica = on;
            ApplyLook();
            if (on) root.Background = new LinearGradientBrush(IsDark() ? Color.FromRgb(0x24, 0x22, 0x2A) : Color.FromRgb(0xEC, 0xEE, 0xF4),
                                                              IsDark() ? Color.FromRgb(0x1C, 0x24, 0x2C) : Color.FromRgb(0xF3, 0xEE, 0xEA), 30);
        }

        void ApplyLook()
        {
            var cols = IsDark() ? (mica ? DarkMica : Dark) : (mica ? LightMica : Light);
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
            if (layer != null) { layer.Background = P("Layer"); layer.BorderBrush = P("CardBorder"); }
            Background = mica ? Brushes.Transparent : P("Bg");
            savedLabel.Foreground = P("Faint");
            root.SetResourceReference(TextElement.ForegroundProperty, "Text");
            DarkTitleBar();
            var ac = cfg.AccentColor;
            res["Accent"] = new SolidColorBrush(Color.FromRgb(ac.R, ac.G, ac.B));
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
            var list = new ListBox { MaxHeight = 300, Width = 250, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = P("Text") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.Items.Add("SF Pro");
            try { foreach (var ff in Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n)) list.Items.Add(ff); } catch { }
            var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
            var frame = new Border { Background = P("Popup"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), BorderBrush = P("Sep"), BorderThickness = new Thickness(1), Child = list };
            TextElement.SetForeground(frame, P("Text"));
            popup.Child = frame;
            btn.Click += delegate { list.SelectedItem = list.Items.Contains(box.Text) ? box.Text : null; if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem); popup.IsOpen = true; };
            list.SelectionChanged += delegate
            {
                if (!popup.IsOpen || list.SelectedItem == null) return;
                box.Text = (string)list.SelectedItem;
                popup.IsOpen = false;
            };
            dp.Children.Add(btn);
            dp.Children.Add(popup);   // zero-size; the text box must stay last so it fills the row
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
                case "Clipboard": PageClipboard(); break;
                case "Folders": PageFolders(); break;
                case "Actions": PageActions(); break;
                case "Tools": PageTools(); break;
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
            Row(c, "Frosted glass", "Blurs what's behind the island. While on, the island doesn't appear in screenshots or screen sharing.", Toggle(cfg.glass, v => cfg.glass = v));
            Row(c, "Glass tint", "Lower is clearer, higher is darker", SliderBox(15, 95, cfg.glassTint * 100, 5, v => v.ToString("0") + "%", v => cfg.glassTint = v / 100));
            Row(c, "Settings window", null, Seg(new[] { "Dark", "Light", "System" }, new[] { "dark", "light", "system" }, cfg.settingsTheme ?? "dark", v =>
            {
                cfg.settingsTheme = v;
                ApplyLook();
                Dispatcher.BeginInvoke(new Action(() => ShowPage("General")));
            }));
            Row(c, "Accent colour", "The first one follows your Windows accent colour", AccentPicker());

            Caption("Position");
            c = Card();
            Row(c, "Edge", null, Seg(new[] { "Top", "Bottom" }, new[] { "top", "bottom" }, cfg.position, v => cfg.position = v));
            Row(c, "Distance from edge", null, SliderBox(0, 48, cfg.offset, 1, v => v.ToString("0") + " px", v => cfg.offset = (int)v));
            int n = 1;
            try { n = System.Windows.Forms.Screen.AllScreens.Length; } catch { }
            var labels = new List<string> { "Main" };
            var values = new List<string> { "primary" };
            for (int i = 1; i <= Math.Max(1, n); i++) { labels.Add(i.ToString()); values.Add(i.ToString()); }
            Row(c, "Screen", "Where the island lives when idle", Seg(labels.ToArray(), values.ToArray(), cfg.island.monitor, v => cfg.island.monitor = v));

            Caption("Behaviour");
            c = Card();
            Row(c, "Start with Windows", null, ToggleDirect(Startup.IsEnabled(), Startup.Set));
            Row(c, "Hide during full-screen apps", "Games, full-screen video, presentations", Toggle(cfg.hideInFullscreen, v => cfg.hideInFullscreen = v));
            Row(c, "Drag detection", "Smart: real file drags. Always: any mouse drag. Edge: only when you drag onto the island.",
                Seg(new[] { "Smart", "Always", "Edge" }, new[] { "smart", "always", "edge" }, cfg.dragDetection, v => cfg.dragDetection = v));
            Row(c, "Tiles per row", null, SliderBox(1, 5, cfg.columns, 1, v => v.ToString("0"), v => cfg.columns = (int)v));
        }

        void PageIsland()
        {
            var i = cfg.island;
            Caption("When idle");
            var c = Card();
            Row(c, "Show the clock", "Off: the island only appears for drops, copies and jobs", Toggle(i.enabled, v => i.enabled = v));
            Row(c, "Show the date next to the time", null, Toggle(i.showDate, v => i.showDate = v));
            Row(c, "Time format", "HH:mm, HH:mm:ss, h:mm tt …", Field(i.timeFormat, 160, v => i.timeFormat = v));
            Row(c, "Date format", "dddd, d MMMM · ddd d MMM · dd.MM.yyyy …", Field(i.dateFormat, 160, v => i.dateFormat = v));
            Row(c, "Language for dates", "en-GB, pl-PL …", Field(i.culture, 160, v => i.culture = v));
            Row(c, "Opacity under the mouse", "It fades so you can click what's underneath", SliderBox(0, 100, i.ghostOpacity * 100, 5, v => v.ToString("0") + "%", v => i.ghostOpacity = v / 100));

            Caption("Media");
            c = Card();
            Row(c, "Show what's playing", "Album art, title and time left. Opens to controls, seek bar and the source app.", Toggle(i.media, v => i.media = v));

            Caption("Opened island");
            c = Card();
            Row(c, "Open after resting the mouse", "On the island or at the very top edge", SliderBox(0, 1500, i.peekDwellMs, 50, v => v.ToString("0") + " ms", v => i.peekDwellMs = (int)v));
            var chips = new WrapPanel();
            foreach (var kv in new[] { new[] { "cpu", "CPU" }, new[] { "ram", "Memory" }, new[] { "disk", "Disk" }, new[] { "battery", "Battery" }, new[] { "volume", "Volume" }, new[] { "net", "Network speed" }, new[] { "uptime", "Uptime" } })
            {
                string key = kv[0];
                var cb = new CheckBox { Content = kv[1], Style = (Style)res["Chip"], IsChecked = i.info.Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase)) };
                cb.Click += delegate
                {
                    var order = new[] { "cpu", "ram", "disk", "battery", "volume", "uptime", "net" };
                    var set = new HashSet<string>(i.info.Select(x => x.ToLowerInvariant()));
                    if (cb.IsChecked == true) set.Add(key); else set.Remove(key);
                    i.info = order.Where(x => set.Contains(x)).ToList();
                    Changed();
                };
                chips.Children.Add(cb);
            }
            WideRow(c, "System info", "Click one in the island to open Task Manager. Volume: scroll over it to change, click to mute.", chips);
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

        static bool HasFolder(ActionDef a)
        {
            string t = (a.type ?? "").ToLowerInvariant();
            return t == "copy" || t == "move" || t == "savetext" || t == "saveimage" || t == "openfolder" || !string.IsNullOrEmpty(a.dest);
        }

        void PageFolders()
        {
            Para("Where copy, move, backup and download actions put things. Network paths work (\\\\serverus\\Movies), and so do placeholders: {computer}, {date}, {desktop}, {downloads} …");
            if (undoAction != null)
            {
                var undoBar = new Border { Background = P("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 8, 8), Margin = new Thickness(0, 0, 0, 14) };
                var dp = new DockPanel();
                var undo = Btn("Undo", true, delegate
                {
                    cfg.actions.Insert(Math.Min(undoIndex, cfg.actions.Count), undoAction);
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
            foreach (var a in cfg.actions)
            {
                if (!HasFolder(a)) continue;
                var act = a;
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(FolderBox(a.dest, v => act.dest = v, 260));
                var del = Btn("", false, delegate
                {
                    undoIndex = cfg.actions.IndexOf(act);
                    undoAction = act;
                    cfg.actions.Remove(act);
                    Changed();
                    ShowPage("Folders");
                });
                del.Content = Ico("trash-2", 15, null);
                del.ToolTip = "Remove this target";
                del.Margin = new Thickness(6, 0, 0, 0);
                line.Children.Add(del);
                Row(c, a.name ?? a.type, TypeLabel(a), line);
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

            Action fill = null;
            Action<int> select = null;
            fill = delegate
            {
                list.Items.Clear();
                foreach (var a in cfg.actions) list.Items.Add(ActionItem(a));
                if (selAction >= cfg.actions.Count) selAction = cfg.actions.Count - 1;
                if (selAction >= 0) list.SelectedIndex = selAction;
            };
            select = idx =>
            {
                editor.Children.Clear();
                if (idx < 0 || idx >= cfg.actions.Count) return;
                selAction = idx;
                BuildEditor(editor, cfg.actions[idx], delegate { int keep = list.SelectedIndex; list.Items[keep] = ActionItem(cfg.actions[keep]); list.SelectedIndex = keep; });
            };
            list.SelectionChanged += delegate { if (list.SelectedIndex >= 0 && list.SelectedIndex != selAction) select(list.SelectedIndex); };

            bar.Children.Add(Btn("Add", true, delegate
            {
                cfg.actions.Add(new ActionDef { name = "New action", icon = "star", type = "copy", match = new List<string> { "any" } });
                selAction = cfg.actions.Count - 1; fill(); select(selAction); Changed();
            }));
            bar.Children.Add(Btn("Duplicate", false, delegate
            {
                if (selAction < 0) return;
                var s = cfg.actions[selAction];
                var d = new ActionDef { name = s.name + " copy", icon = s.icon, type = s.type, match = s.match == null ? null : new List<string>(s.match), on = s.on, dest = s.dest,
                                        exe = s.exe, args = s.args, perFile = s.perFile, outName = s.outName, showWindow = s.showWindow, color = s.color, hint = s.hint };
                cfg.actions.Insert(selAction + 1, d);
                selAction++; fill(); select(selAction); Changed();
            }));
            bar.Children.Add(Btn("Delete", false, delegate
            {
                if (selAction < 0 || cfg.actions.Count == 0) return;
                cfg.actions.RemoveAt(selAction);
                if (selAction >= cfg.actions.Count) selAction = cfg.actions.Count - 1;
                fill(); select(selAction); Changed();
            }));
            bar.Children.Add(Btn("↑", false, delegate
            {
                if (selAction <= 0) return;
                var a = cfg.actions[selAction]; cfg.actions.RemoveAt(selAction); cfg.actions.Insert(--selAction, a);
                fill(); Changed();
            }));
            bar.Children.Add(Btn("↓", false, delegate
            {
                if (selAction < 0 || selAction >= cfg.actions.Count - 1) return;
                var a = cfg.actions[selAction]; cfg.actions.RemoveAt(selAction); cfg.actions.Insert(++selAction, a);
                fill(); Changed();
            }));

            if (selAction < 0 && cfg.actions.Count > 0) selAction = 0;
            fill();
            select(selAction);
        }

        UIElement ActionItem(ActionDef a)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Left };
            if (!string.IsNullOrEmpty(a.color)) circle.Background = new SolidColorBrush(ToColor(a.color, "#0A84FF"));
            else circle.SetResourceReference(Border.BackgroundProperty, "Accent");
            var ci = Ico(Glyphs.Get(a.icon, null), 15, Brushes.White);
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
            string what = a.match == null || a.match.Count == 0 ? "anything" : string.Join(", ", a.match);
            switch (t)
            {
                case "copy": return "Copy (robocopy) · " + what;
                case "move": return "Move (robocopy) · " + what;
                case "run": return (string.IsNullOrEmpty(a.exe) ? "Run" : a.exe) + (a.perFile ? " per file" : "") + " · " + what;
                case "copypath": return "Copy path · " + what;
                case "savetext": return "Save text";
                case "saveimage": return "Save picture";
                case "openurl": return "Open link";
                case "openfolder": return "Open folder";
            }
            return t;
        }

        void BuildEditor(StackPanel host, ActionDef a, Action refresh)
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
            var types = new[] { "copy", "move", "run", "copyPath", "saveText", "saveImage", "openUrl", "openFolder" };
            var typeNames = new[] { "Copy", "Move", "Run a program", "Copy path", "Save text", "Save picture", "Open link", "Open folder" };
            var typeBox = new WrapPanel();
            string grp = "type" + (segN++);
            for (int k = 0; k < types.Length; k++)
            {
                string tv = types[k];
                var rb = new RadioButton { Content = typeNames[k], GroupName = grp, Style = (Style)res["RadioChip"], IsChecked = string.Equals(tv, a.type, StringComparison.OrdinalIgnoreCase) };
                rb.Click += delegate { a.type = tv; refresh(); Changed(); };
                typeBox.Children.Add(rb);
            }
            Row(c, "Does", "Copy and Move use robocopy", typeBox);
            Row(c, "Shows for", "image, video, audio, archive, document, folder, file, any, text, url, ytdlp, fileurl, magnet or .ext, comma-separated",
                Field(a.match == null ? "" : string.Join(", ", a.match), 240, v =>
                {
                    a.match = v.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                    refresh();
                }));
            string on = string.IsNullOrEmpty(a.on) ? "both" : a.on.ToLowerInvariant();
            Row(c, "When", null, Seg(new[] { "Both", "Dragging", "Copying" }, new[] { "both", "drag", "clipboard" }, on, v => a.on = v == "both" ? null : v));

            Caption("Where & how", host);
            c = Card(host);
            Row(c, "Folder", "Destination, or where outputs go (empty = next to the file)", FolderBox(a.dest, v => a.dest = v, 230));
            Row(c, "Program", "7z, ffmpeg, yt-dlp or a full path (for “run”)", Field(a.exe, 230, v => { a.exe = v; refresh(); }));
            var args = new TextBox { Text = a.args ?? "", AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 58, VerticalContentAlignment = VerticalAlignment.Top,
                                     FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
            args.TextChanged += delegate { if (loading) return; a.args = args.Text; Changed(); };
            WideRow(c, "Arguments", "{file} {files} {out:.jpg} {url} {dest} {date} {computer} … ({file}, {files}, {out:…}, {url} come quoted)", args);
            Row(c, "Run once per file", null, Toggle(a.perFile, v => { a.perFile = v; refresh(); }));
            Row(c, "Output name", "Used by {out:…}. Default {stem} per file, {first} for a batch", Field(a.outName, 230, v => a.outName = string.IsNullOrWhiteSpace(v) ? null : v));
            Row(c, "Show a console window", "Instead of the progress ring", Toggle(a.showWindow, v => a.showWindow = v));

            Caption("Look", host);
            c = Card(host);
            Row(c, "Subtitle", "Small line under the name (empty = automatic)", Field(a.hint, 230, v => a.hint = string.IsNullOrWhiteSpace(v) ? null : v));
            var colRow = new StackPanel { Orientation = Orientation.Horizontal };
            var sw = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
            Action paint = delegate
            {
                if (string.IsNullOrEmpty(a.color)) sw.SetResourceReference(Border.BackgroundProperty, "Accent");
                else sw.Background = new SolidColorBrush(ToColor(a.color, "#0A84FF"));
            };
            paint();
            colRow.Children.Add(sw);
            colRow.Children.Add(Field(a.color, 110, v => { a.color = string.IsNullOrWhiteSpace(v) ? null : v.Trim(); paint(); refresh(); }));
            Row(c, "Colour", "#RRGGBB (empty = accent colour)", colRow);
            stacked = false;
            loading = false;
        }

        void PageTools()
        {
            Caption("Programs");
            var c = Card();
            foreach (var t in new[] { new[] { "7z", "7-Zip", "winget install 7zip.7zip" }, new[] { "ffmpeg", "ffmpeg", "winget install Gyan.FFmpeg" }, new[] { "yt-dlp", "yt-dlp", "winget install yt-dlp.yt-dlp" }, new[] { "aria2c", "aria2", "winget install aria2.aria2" } })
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

            Caption("Video links (yt-dlp)");
            c = Card();
            int known = 0;
            try { known = YtdlpSites.Count; } catch { }
            Para(known + " supported sites are recognised from yt-dlp's own list.", c);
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
            host.Children.Add(new Border { Background = P("Card"), BorderBrush = P("CardBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                                           Padding = new Thickness(16, 2, 16, 2), Margin = new Thickness(0, 0, 0, 20), Child = sp });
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

        FrameworkElement AccentPicker()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var presets = new[] { "system", "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F", "#FF453A", "#FF9F0A", "#FFD60A", "#30D158", "#64D2FF", "#8E8E93" };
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
                var sc = col == "system" ? Config.SystemAccent() : System.Drawing.Color.Empty;
                ring.Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
                                          Background = col == "system" ? (Brush)new SolidColorBrush(Color.FromRgb(sc.R, sc.G, sc.B)) : Br(col) };
                if (col == "system") ring.ToolTip = "Windows accent colour";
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
                var acc = cfg.AccentColor;
                res["Accent"] = new SolidColorBrush(Color.FromRgb(acc.R, acc.G, acc.B));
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

  <Style x:Key='Seg' TargetType='RadioButton'>
    <Setter Property='Cursor' Value='Hand'/>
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
        <Grid Margin='0,1'>
          <Border x:Name='b' CornerRadius='6' Background='Transparent' Padding='12,8'>
            <ContentPresenter/>
          </Border>
          <Border x:Name='pill' Width='3' Height='16' CornerRadius='1.5' HorizontalAlignment='Left' Background='{DynamicResource Accent}' Visibility='Collapsed'/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource NavHover}'/></Trigger>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='b' Property='Background' Value='{DynamicResource NavSel}'/>
            <Setter TargetName='pill' Property='Visibility' Value='Visible'/>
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
