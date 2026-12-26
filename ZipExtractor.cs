using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Zip Extractor")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.7.2")]

// ---------------------------------------------------------------- extraction
public class Extractor
{
    public bool Overwrite;
    public bool SeparateFolders;
    public volatile bool Cancel;
    public Action<int, string> Progress = delegate { };   // permille, text
    public int FilesWritten;
    public List<string> Errors = new List<string>();

    // Files from this run: never overwritten by another zip in the same run.
    HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    static readonly uint[] CrcTable = MakeCrcTable();
    long total, done;
    int lastPermille = -1;

    public void Run(IList<string> zips, string destination)
    {
        string root = Path.GetFullPath(destination);
        Directory.CreateDirectory(Long(root));

        total = 0;
        foreach (string z in zips)
            try { total += new FileInfo(z).Length; } catch (IOException) { }

        long before = 0;
        foreach (string zip in zips)
        {
            if (Cancel) return;
            string name = Path.GetFileName(zip);
            long size = 0;
            try
            {
                size = new FileInfo(zip).Length;
                string target = root;
                if (SeparateFolders)
                    target = Path.Combine(root, CleanName(Path.GetFileNameWithoutExtension(zip)));
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (Cancel) return;
                        Report(name + "  -  " + entry.FullName);
                        try { ExtractEntry(entry, target); }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { Errors.Add(name + " > " + entry.FullName + ": " + ex.Message); }
                    }
            }
            catch (Exception ex) { Errors.Add(name + ": " + ex.Message); }
            before += size;
            done = before;
            Report(name);
        }
    }

    void ExtractEntry(ZipArchiveEntry entry, string target)
    {
        // Rebuild the path from cleaned parts so nothing can land outside the target.
        string path = target;
        foreach (string part in entry.FullName.Split('/', '\\'))
        {
            if (part == "" || part == ".") continue;
            if (part == "..") throw new InvalidDataException("Skipped: unsafe path.");
            path = Path.Combine(path, CleanName(part));
        }
        if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
        {
            Directory.CreateDirectory(Long(path));
            return;
        }

        object flags = Hidden(entry, "_generalPurposeBitFlag");
        if (flags != null && (Convert.ToInt32(flags) & 1) != 0)
            throw new InvalidDataException("Password-protected files are not supported.");

        string folder = Path.GetDirectoryName(path);
        Directory.CreateDirectory(Long(folder));
        // Write to a temporary name first, so a failure never damages an existing file.
        string temp = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            uint crc = 0xFFFFFFFF;
            long length = 0, start = done;
            using (Stream input = entry.Open())
            using (FileStream output = new FileStream(Long(temp), FileMode.CreateNew))
            {
                byte[] buffer = new byte[131072];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (Cancel) throw new OperationCanceledException();
                    output.Write(buffer, 0, n);
                    for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
                    length += n;
                    if (entry.Length > 0)
                        done = start + (long)(entry.CompressedLength * Math.Min(1.0, (double)length / entry.Length));
                    Report(null);
                }
            }
            object expected = Hidden(entry, "_crc32");
            if (length != entry.Length || (expected != null && Convert.ToUInt32(expected) != ~crc))
                throw new InvalidDataException("The file is damaged inside the zip.");

            try { File.SetLastWriteTime(Long(temp), entry.LastWriteTime.DateTime); }
            catch (ArgumentException) { }

            if (Overwrite && !written.Contains(path) && File.Exists(Long(path))) File.Delete(Long(path));
            else path = FreeName(path);
            File.Move(Long(temp), Long(path));
            written.Add(path);
            FilesWritten++;
        }
        finally { if (File.Exists(Long(temp))) File.Delete(Long(temp)); }
    }

    void Report(string text)
    {
        int p = total == 0 ? 0 : (int)Math.Min(1000, done * 1000 / total);
        if (text == null && p == lastPermille) return;
        lastPermille = p;
        Progress(p, text);
    }

    // "photo.jpg" -> "photo (2).jpg" when the name is already taken.
    static string FreeName(string path)
    {
        string result = path;
        for (int i = 2; File.Exists(Long(result)) || Directory.Exists(Long(result)); i++)
            result = Path.Combine(Path.GetDirectoryName(path),
                Path.GetFileNameWithoutExtension(path) + " (" + i + ")" + Path.GetExtension(path));
        return result;
    }

    // Makes a name from the zip valid on Windows.
    static string CleanName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.TrimEnd(' ', '.');
        if (name == "") return "_";
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return reserved ? "_" + name : name;
    }

    // Prefix that lifts the 260-character path limit.
    static string Long(string path)
    {
        if (path.StartsWith(@"\\?\")) return path;
        return path.StartsWith(@"\\") ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
    }

    // .NET Framework reads these zip header values but does not expose them.
    static object Hidden(ZipArchiveEntry entry, string field)
    {
        FieldInfo f = typeof(ZipArchiveEntry).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance);
        return f == null ? null : f.GetValue(entry);
    }

    static uint[] MakeCrcTable()
    {
        uint[] t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }
}

// -------------------------------------------------------------------- window
public class MainForm : Form
{
    ListBox list = new ListBox();
    Button add = new Button(), remove = new Button(), clear = new Button();
    Button browse = new Button(), extract = new Button(), open = new Button();
    TextBox dest = new TextBox();
    CheckBox separate = new CheckBox(), overwrite = new CheckBox();
    ProgressBar bar = new ProgressBar();
    Label status = new Label();
    Extractor job;
    bool closeWhenDone;

    public MainForm(string[] files)
    {
        SuspendLayout();
        Text = "Zip Extractor";
        Font = new Font("Segoe UI", 9F);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 372);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        AnchorStyles T = AnchorStyles.Top, B = AnchorStyles.Bottom, L = AnchorStyles.Left, R = AnchorStyles.Right;
        Label zipLabel = new Label(), destLabel = new Label();
        zipLabel.Text = "Zip files (add them, or drag them here):";
        destLabel.Text = "Extract to:";
        list.SelectionMode = SelectionMode.MultiExtended;
        list.HorizontalScrollbar = true;
        list.IntegralHeight = false;
        separate.Text = "Put each zip in its own folder";
        overwrite.Text = "Overwrite existing files";
        status.AutoEllipsis = true;
        status.UseMnemonic = false;
        bar.Maximum = 1000;

        Place(zipLabel, 12, 10, 400, 18, T | L);
        // The list sits in a panel because a bare ListBox mis-sizes itself on scaled displays.
        Panel listPanel = new Panel();
        list.Dock = DockStyle.Fill;
        listPanel.Controls.Add(list);
        Place(listPanel, 12, 30, 396, 170, T | B | L | R);
        Place(add, 416, 30, 92, 28, T | R);
        Place(remove, 416, 64, 92, 28, T | R);
        Place(clear, 416, 98, 92, 28, T | R);
        Place(destLabel, 12, 210, 200, 18, B | L);
        Place(dest, 12, 231, 396, 24, B | L | R);
        Place(browse, 416, 229, 92, 28, B | R);
        Place(separate, 12, 262, 210, 22, B | L);
        Place(overwrite, 230, 262, 180, 22, B | L);
        Place(bar, 12, 292, 496, 10, B | L | R);
        Place(status, 12, 308, 496, 18, B | L | R);
        Place(open, 296, 332, 104, 30, B | R);
        Place(extract, 408, 332, 100, 30, B | R);

        add.Text = "Add..."; remove.Text = "Remove"; clear.Text = "Clear";
        browse.Text = "Browse..."; open.Text = "Open folder"; extract.Text = "Extract";
        AcceptButton = extract;

        add.Click += delegate
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose zip files";
                d.Filter = "Zip files (*.zip)|*.zip|All files (*.*)|*.*";
                d.Multiselect = true;
                if (d.ShowDialog(this) == DialogResult.OK) AddFiles(d.FileNames);
            }
        };
        remove.Click += delegate { RemoveSelected(); };
        list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        list.SelectedIndexChanged += delegate { RefreshButtons(); };
        clear.Click += delegate { list.Items.Clear(); RefreshButtons(); };
        dest.TextChanged += delegate { RefreshButtons(); };
        browse.Click += delegate
        {
            string folder = FolderPicker.Show(Handle, dest.Text.Trim());
            if (folder != null) dest.Text = folder;
        };
        open.Click += delegate
        {
            try { Process.Start("explorer.exe", "\"" + Path.GetFullPath(dest.Text.Trim()) + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        };
        extract.Click += delegate { if (job == null) StartJob(); else job.Cancel = true; };
        DragEnter += delegate(object s, DragEventArgs e)
        {
            if (job == null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += delegate(object s, DragEventArgs e)
        {
            if (job != null) return;
            List<string> zips = new List<string>();
            foreach (string f in (string[])e.Data.GetData(DataFormats.FileDrop))
                if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zips.Add(f);
            AddFiles(zips);
        };
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            if (job == null) return;
            job.Cancel = true;      // stop cleanly, then close
            closeWhenDone = true;
            e.Cancel = true;
        };

        ResumeLayout(false);
        PerformLayout();
        MinimumSize = Size;
        AddFiles(files);
        RefreshButtons();
    }

    void Place(Control c, int x, int y, int w, int h, AnchorStyles anchor)
    {
        c.SetBounds(x, y, w, h);
        c.Anchor = anchor;
        Controls.Add(c);
    }

    void AddFiles(IEnumerable<string> files)
    {
        foreach (string f in files)
        {
            if (!File.Exists(f)) continue;
            string full = Path.GetFullPath(f);
            if (list.FindStringExact(full) < 0) list.Items.Add(full);
        }
        RefreshButtons();
    }

    void RemoveSelected()
    {
        if (job != null) return;
        while (list.SelectedIndices.Count > 0) list.Items.RemoveAt(list.SelectedIndices[0]);
        RefreshButtons();
    }

    void RefreshButtons()
    {
        bool idle = job == null, hasDest = dest.Text.Trim() != "";
        list.Enabled = add.Enabled = browse.Enabled = dest.Enabled = separate.Enabled = overwrite.Enabled = idle;
        remove.Enabled = idle && list.SelectedIndices.Count > 0;
        clear.Enabled = idle && list.Items.Count > 0;
        open.Enabled = idle && hasDest;
        extract.Enabled = !idle || (list.Items.Count > 0 && hasDest);
        extract.Text = idle ? "Extract" : "Cancel";
        if (idle && bar.Value == 0)
            status.Text = list.Items.Count == 0 ? "Add one or more zip files to begin."
                : list.Items.Count + " zip file(s) ready." + (hasDest ? "" : " Choose where to extract.");
    }

    void StartJob()
    {
        string target = dest.Text.Trim();
        if (!Path.IsPathRooted(target))
        {
            MessageBox.Show(this, "Please choose a full folder path, for example C:\\Files.", Text);
            return;
        }
        string[] zips = new string[list.Items.Count];
        list.Items.CopyTo(zips, 0);

        Extractor x = new Extractor();
        x.Overwrite = overwrite.Checked;
        x.SeparateFolders = separate.Checked;
        Stopwatch lastUpdate = Stopwatch.StartNew();
        x.Progress = delegate(int p, string text)
        {
            if (lastUpdate.ElapsedMilliseconds < 50) return;   // keep the window responsive
            lastUpdate.Restart();
            BeginInvoke((Action)delegate
            {
                if (job != x) return;
                bar.Value = p;
                if (text != null) status.Text = text;
            });
        };
        job = x;
        bar.Value = 0;
        status.Text = "Extracting...";
        RefreshButtons();

        Thread t = new Thread((ThreadStart)delegate
        {
            try { x.Run(zips, target); }
            catch (Exception ex) { x.Errors.Add(ex.Message); }
            BeginInvoke((Action)delegate { Finish(x); });
        });
        t.IsBackground = true;
        t.Start();
    }

    void Finish(Extractor x)
    {
        job = null;
        if (closeWhenDone) { Close(); return; }
        bar.Value = x.Cancel ? 0 : 1000;
        RefreshButtons();
        status.Text = (x.Cancel ? "Cancelled. " : "Done. ") + x.FilesWritten + " file(s) extracted" +
            (x.Errors.Count > 0 ? ", " + x.Errors.Count + " problem(s)." : ".");
        if (x.Errors.Count > 0)
        {
            int show = Math.Min(10, x.Errors.Count);
            string msg = string.Join("\n\n", x.Errors.GetRange(0, show).ToArray());
            if (x.Errors.Count > show) msg += "\n\n...and " + (x.Errors.Count - show) + " more.";
            MessageBox.Show(this, msg, "Some items could not be extracted", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(args));
    }
}

// ------------------------------------- the normal Windows "Select folder" box
static class FolderPicker
{
    public static string Show(IntPtr owner, string start)
    {
        IFileDialog d = (IFileDialog)new FileOpenDialog();
        try
        {
            uint options;
            d.GetOptions(out options);
            d.SetOptions(options | 0x20 | 0x40);    // pick folders, real folders only
            d.SetTitle("Choose where to extract");
            Guid id = typeof(IShellItem).GUID;
            IShellItem item;
            if (start != "" && Directory.Exists(start) &&
                SHCreateItemFromParsingName(Path.GetFullPath(start), IntPtr.Zero, ref id, out item) == 0)
                d.SetFolder(item);
            if (d.Show(owner) != 0) return null;    // cancelled
            d.GetResult(out item);
            string path;
            item.GetDisplayName(0x80058000, out path);
            return path;
        }
        finally { Marshal.ReleaseComObject(d); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid id, out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialog { }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid id, out IntPtr result);
        void GetParent(out IShellItem item);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
