using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DropDeck
{
    /// <summary>A drop collection: a named set of files and folders gathered over time, to act on together.</summary>
    public sealed class DropColl
    {
        public string name = "";
        public List<string> paths = new List<string>();
    }

    /// <summary>The drop collections: %APPDATA%\DropDeck\collections.json (the single collection.json of before is taken over).</summary>
    static class CollectionStore
    {
        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"); } }
        static string FilePath { get { return Path.Combine(Dir, "collections.json"); } }

        public static List<DropColl> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var l = new JavaScriptSerializer().Deserialize<List<DropColl>>(File.ReadAllText(FilePath));
                    if (l != null) { l.RemoveAll(c => c == null || c.paths == null || c.paths.Count == 0); return l; }
                }
                string old = Path.Combine(Dir, "collection.json");
                if (File.Exists(old))
                {
                    var paths = new JavaScriptSerializer().Deserialize<List<string>>(File.ReadAllText(old)) ?? new List<string>();
                    paths.RemoveAll(string.IsNullOrWhiteSpace);
                    var l = new List<DropColl>();
                    if (paths.Count > 0) l.Add(new DropColl { name = "Collection 1", paths = paths });
                    Save(l);
                    try { File.Delete(old); } catch { }
                    return l;
                }
            }
            catch (Exception ex) { Program.Log(new Exception("Collections: " + ex.Message, ex)); }
            return new List<DropColl>();
        }

        public static void Save(List<DropColl> l)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(l));
            }
            catch (Exception ex) { Program.Log(new Exception("Collections: " + ex.Message, ex)); }
        }
    }

    /// <summary>Windows' own "choose a folder" and "save as" dialogs, for actions that ask where their result goes.</summary>
    static class Ask
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialogCls { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint c, IntPtr spec);
            void SetFileTypeIndex(uint i);
            void GetFileTypeIndex(out uint i);
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem si);
            void SetFolder(IShellItem si);
            void GetFolder(out IShellItem si);
            void GetCurrentSelection(out IShellItem si);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem si);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem si);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

        /// <summary>A folder, or null when cancelled.</summary>
        public static string Folder(IWin32Window owner, string title, string start)
        {
            var d = (IFileDialog)new FileOpenDialogCls();
            try
            {
                d.SetOptions(0x20 | 0x40 | 0x800);   // pick folders, file system only, path must exist
                d.SetTitle(title);
                d.SetOkButtonLabel("Choose");
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start))
                {
                    try { var iid = typeof(IShellItem).GUID; IShellItem si; SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out si); d.SetFolder(si); } catch { }
                }
                if (d.Show(owner == null ? IntPtr.Zero : owner.Handle) != 0) return null;   // cancelled
                IShellItem r; d.GetResult(out r);
                string p; r.GetDisplayName(0x80058000, out p);   // SIGDN_FILESYSPATH
                return p;
            }
            finally { Marshal.ReleaseComObject(d); }
        }

        /// <summary>A file to save to, or null when cancelled.</summary>
        public static string SaveAs(IWin32Window owner, string title, string startDir, string name, string ext)
        {
            using (var d = new SaveFileDialog { Title = title, FileName = name, OverwritePrompt = true, AddExtension = true })
            {
                if (!string.IsNullOrEmpty(ext))
                {
                    d.DefaultExt = ext.TrimStart('.');
                    d.Filter = ext.TrimStart('.').ToUpperInvariant() + " file|*" + ext + "|All files|*.*";
                }
                if (!string.IsNullOrEmpty(startDir) && Directory.Exists(startDir)) d.InitialDirectory = startDir;
                return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
            }
        }
    }
}
