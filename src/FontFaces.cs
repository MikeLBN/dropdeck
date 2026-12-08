using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DropDeck
{
    /// <summary>
    /// What a font family really comes in, straight from Windows (DirectWrite): every installed face with its
    /// weight (100–900) and width (1 ultra-condensed … 5 normal … 9 ultra-expanded), and the name GDI knows that
    /// exact face by — so Control Center offers only real options, and the island draws the real face (nothing synthesised).
    /// </summary>
    static class FontFaces
    {
        public sealed class Face
        {
            public int Weight, Stretch;
            public string Win32Family;   // what GDI calls it
            public bool Win32Bold;       // the face is the "Bold" style of that GDI family
        }

        public static readonly string[] StretchNames = { "", "Ultra Condensed", "Extra Condensed", "Condensed", "Semi Condensed", "Normal", "Semi Expanded", "Expanded", "Extra Expanded", "Ultra Expanded" };

        [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteFactory
        {
            [PreserveSig] int GetSystemFontCollection(out IDWriteFontCollection collection, [MarshalAs(UnmanagedType.Bool)] bool checkForUpdates);
        }

        [ComImport, Guid("a84cee02-3eea-4eee-a827-87c1a02a0fcc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteFontCollection
        {
            [PreserveSig] uint GetFontFamilyCount();
            [PreserveSig] int GetFontFamily(uint index, out IDWriteFontFamily family);
            [PreserveSig] int FindFamilyName([MarshalAs(UnmanagedType.LPWStr)] string name, out uint index, [MarshalAs(UnmanagedType.Bool)] out bool exists);
        }

        [ComImport, Guid("da20d8ef-812a-4c43-9802-62ec4abd7add"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteFontFamily
        {
            // IDWriteFontList
            [PreserveSig] int GetFontCollection(out IntPtr collection);
            [PreserveSig] uint GetFontCount();
            [PreserveSig] int GetFont(uint index, out IDWriteFont font);
            // IDWriteFontFamily
            [PreserveSig] int GetFamilyNames(out IDWriteLocalizedStrings names);
        }

        [ComImport, Guid("acd16696-8c14-4f5d-877e-fe3fc1d32737"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteFont
        {
            [PreserveSig] int GetFontFamily(out IntPtr family);
            [PreserveSig] int GetWeight();
            [PreserveSig] int GetStretch();
            [PreserveSig] int GetStyle();
            [PreserveSig] int IsSymbolFont();
            [PreserveSig] int GetFaceNames(out IDWriteLocalizedStrings names);
            [PreserveSig] int GetInformationalStrings(int id, out IDWriteLocalizedStrings strings, [MarshalAs(UnmanagedType.Bool)] out bool exists);
            [PreserveSig] int GetSimulations();
        }

        [ComImport, Guid("08256209-099a-4b34-b86d-c22b110e7771"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteLocalizedStrings
        {
            [PreserveSig] uint GetCount();
            [PreserveSig] int FindLocaleName([MarshalAs(UnmanagedType.LPWStr)] string locale, out uint index, [MarshalAs(UnmanagedType.Bool)] out bool exists);
            [PreserveSig] int GetLocaleNameLength(uint index, out uint length);
            [PreserveSig] int GetLocaleName(uint index, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, uint size);
            [PreserveSig] int GetStringLength(uint index, out uint length);
            [PreserveSig] int GetString(uint index, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, uint size);
        }

        [DllImport("dwrite.dll")] static extern int DWriteCreateFactory(int type, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        static IDWriteFontCollection sys;
        static readonly Dictionary<string, List<Face>> cache = new Dictionary<string, List<Face>>(StringComparer.OrdinalIgnoreCase);

        static IDWriteFontCollection SystemCollection()
        {
            if (sys != null) return sys;
            var iid = typeof(IDWriteFactory).GUID;
            object f;
            if (DWriteCreateFactory(0, ref iid, out f) != 0) return null;   // shared factory
            IDWriteFontCollection c;
            if (((IDWriteFactory)f).GetSystemFontCollection(out c, false) != 0) return null;
            sys = c;
            return c;
        }

        static string Str(IDWriteLocalizedStrings s)
        {
            if (s == null || s.GetCount() == 0) return null;
            uint i; bool ok;
            if (s.FindLocaleName("en-us", out i, out ok) != 0 || !ok) i = 0;
            uint len;
            if (s.GetStringLength(i, out len) != 0) return null;
            var sb = new StringBuilder((int)len + 1);
            return s.GetString(i, sb, len + 1) == 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// The family's real upright faces. "SF Pro" also covers SF Pro Display / Text; a family's separate width
        /// families ("Bahnschrift SemiCondensed", "SF Pro Display Condensed") count too.
        /// </summary>
        public static List<Face> Of(string family)
        {
            string fam = string.IsNullOrWhiteSpace(family) ? "SF Pro" : family.Trim();
            List<Face> l;
            if (cache.TryGetValue(fam, out l)) return l;
            l = new List<Face>();
            try
            {
                var c = SystemCollection();
                if (c != null)
                {
                    var bases = new List<string> { fam };
                    if (fam.Equals("SF Pro", StringComparison.OrdinalIgnoreCase) || fam.Equals("Blink", StringComparison.OrdinalIgnoreCase) || fam.Equals("BlinkMacSystemFont", StringComparison.OrdinalIgnoreCase))
                        bases.AddRange(new[] { "SF Pro", "SF Pro Display", "SF Pro Text" });
                    uint n = c.GetFontFamilyCount();
                    for (uint fi = 0; fi < n; fi++)
                    {
                        IDWriteFontFamily ff;
                        if (c.GetFontFamily(fi, out ff) != 0 || ff == null) continue;
                        IDWriteLocalizedStrings names;
                        string name = ff.GetFamilyNames(out names) == 0 ? Str(names) : null;
                        if (name == null || !bases.Any(b => name.Equals(b, StringComparison.OrdinalIgnoreCase) || name.StartsWith(b + " ", StringComparison.OrdinalIgnoreCase))) continue;
                        // "SF Pro Rounded" etc. are other designs, not widths: only the base itself or base + a width word
                        string rest = bases.Select(b => name.Length > b.Length && name.StartsWith(b + " ", StringComparison.OrdinalIgnoreCase) ? name.Substring(b.Length + 1) : name.Equals(b, StringComparison.OrdinalIgnoreCase) ? "" : null)
                                           .Where(x => x != null).OrderBy(x => x.Length).FirstOrDefault();
                        if (rest == null || (rest.Length > 0 && !IsWidthWord(rest))) continue;
                        uint count = ff.GetFontCount();
                        for (uint i = 0; i < count; i++)
                        {
                            IDWriteFont font;
                            if (ff.GetFont(i, out font) != 0 || font == null) continue;
                            if (font.GetSimulations() != 0 || font.GetStyle() != 0) continue;   // real faces only, upright
                            IDWriteLocalizedStrings w32, w32sub;
                            bool ex1, ex2;
                            string gdi = font.GetInformationalStrings(11, out w32, out ex1) == 0 && ex1 ? Str(w32) : null;       // WIN32_FAMILY_NAMES
                            string sub = font.GetInformationalStrings(12, out w32sub, out ex2) == 0 && ex2 ? Str(w32sub) : null; // WIN32_SUBFAMILY_NAMES
                            if (string.IsNullOrEmpty(gdi)) continue;
                            var face = new Face { Weight = font.GetWeight(), Stretch = font.GetStretch(), Win32Family = gdi, Win32Bold = sub != null && sub.StartsWith("Bold", StringComparison.OrdinalIgnoreCase) };
                            if (!l.Any(x => x.Weight == face.Weight && x.Stretch == face.Stretch && x.Win32Family == face.Win32Family)) l.Add(face);
                        }
                    }
                }
            }
            catch (Exception ex) { Program.Log(new Exception("Font faces of " + fam + ": " + ex.Message, ex)); }
            cache[fam] = l;
            return l;
        }

        static bool IsWidthWord(string s)
        {
            string t = s.Replace(" ", "").ToLowerInvariant();
            return new[] { "ultracondensed", "extracondensed", "condensed", "semicondensed", "narrow", "compressed", "extracompressed", "ultracompressed",
                           "semiexpanded", "expanded", "extraexpanded", "ultraexpanded", "extended", "wide" }.Any(w => t == w || t.EndsWith(w));
        }

        /// <summary>The face to draw for a weight and width: the same width if the family has it, then the nearest weight.</summary>
        public static Face Pick(string family, int weight, int stretch, bool display)
        {
            var faces = Of(family);
            if (faces.Count == 0) return null;
            if (stretch <= 0) stretch = 5;
            var same = faces.Where(f => f.Stretch == stretch).ToList();
            if (same.Count == 0) same = faces.Where(f => f.Stretch == 5).ToList();
            if (same.Count == 0) same = faces;
            int best = same.OrderBy(f => Math.Abs(f.Weight - weight)).ThenBy(f => f.Weight).First().Weight;
            var atBest = same.Where(f => f.Weight == best).ToList();
            // optical sizes (SF Pro Display for big text, SF Pro Text for small) when the family has both
            return atBest.FirstOrDefault(f => f.Win32Family.IndexOf(display ? "Display" : "Text", StringComparison.OrdinalIgnoreCase) >= 0) ?? atBest[0];
        }

        public static string WeightName(int w)
        {
            switch ((w + 50) / 100 * 100)
            {
                case 100: return "Thin";
                case 200: return "Ultralight";
                case 300: return "Light";
                case 400: return "Regular";
                case 500: return "Medium";
                case 600: return "Semibold";
                case 700: return "Bold";
                case 800: return "Heavy";
                case 900: return "Black";
            }
            return w.ToString();
        }
    }
}
