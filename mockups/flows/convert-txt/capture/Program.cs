using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Parrat.Core.Interfaces;
using Parrat.Core.Services;
using Parrat.UI.Forms;

// Captures every state of the Convert .txt to .hl7 dialog as a PNG.
// Usage: Capture.exe <samples folder> <output folder>
// Must run in an interactive Windows session: the shots are copied from the screen.
internal static class Program
{
    private static readonly Color Backdrop = Color.FromArgb(0xEF, 0xEF, 0xEF);
    private static string _outDir = "";
    private static StreamWriter _log = null!;

    [STAThread]
    private static void Main(string[] args)
    {
        var samples = Path.GetFullPath(args[0]);
        _outDir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(_outDir);
        _log = new StreamWriter(Path.Combine(_outDir, "capture.log")) { AutoFlush = true };

        ApplicationConfiguration.Initialize();

        // A flat backdrop in the canvas colour, so the rounded window corners blend into the canvas.
        var backdrop = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            BackColor = Backdrop,
            StartPosition = FormStartPosition.Manual,
            Bounds = Screen.PrimaryScreen!.Bounds,
            ShowInTaskbar = false
        };
        backdrop.Show();

        var form = new ConvertTxtForm(new ConvertTxtService(), new NoLogger());
        form.Shown += async (_, _) =>
        {
            try { await Run(form, samples); Log("done"); }
            catch (Exception ex) { Log("FAILED: " + ex); }
            finally { File.WriteAllText(Path.Combine(_outDir, "finished.txt"), "finished"); Application.Exit(); }
        };
        Application.Run(form);
    }

    private static async Task Run(ConvertTxtForm form, string samples)
    {
        var clean = Path.Combine(samples, "parkland-synthetic.txt");

        // Timing run: with a bench.txt holding a case count multiplier in the samples folder, loads a year folder
        // of that size instead of taking shots.
        var bench = Path.Combine(samples, "bench.txt");
        if (File.Exists(bench))
        {
            var big = string.Concat(Enumerable.Repeat(File.ReadAllText(clean), int.Parse(File.ReadAllText(bench).Trim())));
            var year = Path.Combine(samples, "bench", "Parkland", "2025");
            Directory.CreateDirectory(year);
            for (int month = 1; month <= 12; month++)
                File.WriteAllText(Path.Combine(year, $"Parkland_2025_{month:D2}.txt"), big);

            Log($"bench: folder written, loading");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            form.LoadFile(year);
            Application.DoEvents();
            var rows = ((DataGridView)form.Controls.Find("gridCases", true)[0]).Rows.Count;
            Log($"bench: {rows} rows loaded in {timer.ElapsedMilliseconds} ms");
            timer.Restart();
            var service = new ConvertTxtService();
            var plan = service.PlanFolder(year, "Parkland");
            service.WriteCombinedHl7(plan.ToConvert.Select(f => f.Preview), Path.Combine(samples, "bench.hl7"));
            Log($"bench: parsed again and wrote one file in {timer.ElapsedMilliseconds} ms");
            return;
        }
        var changed = Path.Combine(samples, "parkland-layout-changed.txt");
        foreach (var old in Directory.GetFiles(samples, "*.hl7")) File.Delete(old);

        // A facility's year folder: two months to convert (one with a changed layout) and one already converted.
        var folder = Path.Combine(samples, "Parkland", "2025");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        File.Copy(clean, Path.Combine(folder, "Parkland_2025_01.txt"));
        File.Copy(clean, Path.Combine(folder, "Parkland_2025_02.txt"));
        File.Copy(changed, Path.Combine(folder, "Parkland_2025_03.txt"));
        File.WriteAllText(Path.Combine(folder, "2025_Parkland_7120090_01.hl7"), "");

        var txtInput = (TextBox)form.Controls.Find("txtInput", true)[0];
        var cmbFacility = (ComboBox)form.Controls.Find("cmbFacility", true)[0];
        var btnBrowse = (Button)form.Controls.Find("btnBrowse", true)[0];
        var btnConvert = (Button)form.Controls.Find("btnConvert", true)[0];
        var grid = (DataGridView)form.Controls.Find("gridCases", true)[0];

        Log($"dpi={form.DeviceDpi} form={form.Bounds} screen={Screen.PrimaryScreen!.Bounds}");
        await BringToFront(form);
        Shot(form, "opened");

        // Browse: the picker opens on the samples folder because the box holds a path there.
        txtInput.Text = clean;
        form.BeginInvoke(() => btnBrowse.PerformClick());
        var dialog = await WaitForDialog(form);
        txtInput.Text = "";
        await Task.Delay(1500);
        Shot(form, "browse", dialog);
        PostMessage(dialog, WM_CLOSE, 0, 0);
        await WaitForNoDialog(form);

        form.LoadFile(clean);
        await Task.Delay(600);
        Shot(form, "ready");

        cmbFacility.SelectedItem = "Portsmouth";
        await Task.Delay(600);
        Shot(form, "no-cases");

        form.LoadFile(changed);
        grid.CurrentCell = grid.Rows[1].Cells["CaseNum"];
        await Task.Delay(600);
        Shot(form, "missing");

        // Correct two cells the way a user would: open the cell editor, type, commit.
        await Edit(grid, 1, "MRN", "M100102");
        await Edit(grid, 1, "DOB", "07/22/1949");
        await Task.Delay(600);
        Shot(form, "edited");

        // A value the converter cannot use is refused and the cell stays open.
        grid.CurrentCell = grid.Rows[2].Cells["DOB"];
        grid.BeginEdit(true);
        grid.EditingControl!.Text = "1971-12-01";
        Tap(VK_RETURN);
        await Task.Delay(800);
        Log($"invalid: still editing={grid.IsCurrentCellInEditMode}");
        Shot(form, "invalid");
        Tap(VK_ESCAPE);
        await Task.Delay(400);

        // Choosing another file while corrections are unwritten asks first.
        form.BeginInvoke(() => form.LoadFile(clean));
        dialog = await WaitForDialog(form);
        await Task.Delay(600);
        Shot(form, "discard", dialog);
        PostMessage(dialog, WM_COMMAND, IDYES, 0);
        await WaitForNoDialog(form);

        // A path that does not exist, typed into the box.
        form.BeginInvoke(() => form.LoadFile(Path.Combine(samples, "parkland-2026-11.txt")));
        dialog = await WaitForDialog(form);
        await Task.Delay(600);
        Shot(form, "not-found", dialog);
        PostMessage(dialog, WM_CLOSE, 0, 0);
        await WaitForNoDialog(form);

        form.LoadFile(clean);
        await Task.Delay(400);
        form.BeginInvoke(() => btnConvert.PerformClick());
        dialog = await WaitForDialog(form);
        await Task.Delay(1500);
        Shot(form, "save", dialog);
        PostMessage(dialog, WM_COMMAND, IDOK, 0);

        // The save dialog closes and the completion message takes its place.
        var saveDialog = dialog;
        for (int i = 0; i < 100 && (dialog = FindDialog(form)) == saveDialog || dialog == IntPtr.Zero; i++)
            await Task.Delay(100);
        await Task.Delay(600);
        Shot(form, "complete", dialog);
        PostMessage(dialog, WM_COMMAND, IDNO, 0);
        await WaitForNoDialog(form);
        Log($"outputs={string.Join(",", Directory.GetFiles(samples, "*.hl7").Select(Path.GetFileName))}");

        // A folder: every report that has no HL7 yet, each case labelled with its source.
        form.LoadFile(folder);
        await Task.Delay(600);
        Shot(form, "folder-ready");

        form.BeginInvoke(() => btnConvert.PerformClick());
        dialog = await WaitForDialog(form);
        await Task.Delay(600);
        Shot(form, "folder-confirm", dialog);
        PostMessage(dialog, WM_COMMAND, IDOK, 0);

        var confirmDialog = dialog;
        for (int i = 0; i < 100 && (dialog = FindDialog(form)) == confirmDialog || dialog == IntPtr.Zero; i++)
            await Task.Delay(100);
        await Task.Delay(600);
        Shot(form, "folder-complete", dialog);
        PostMessage(dialog, WM_COMMAND, IDNO, 0);
        await WaitForNoDialog(form);
        Log($"folder outputs={string.Join(",", Directory.GetFiles(folder, "*.hl7").Select(Path.GetFileName))}");

        // Combined: the same folder with nothing converted yet and a month absent, written as one file.
        foreach (var old in Directory.GetFiles(folder, "*.hl7")) File.Delete(old);
        File.Copy(clean, Path.Combine(folder, "Parkland_2025_05.txt"));
        form.LoadFile(folder);
        ((CheckBox)form.Controls.Find("chkCombine", true)[0]).Checked = true;
        await Task.Delay(600);
        form.BeginInvoke(() => btnConvert.PerformClick());
        dialog = await WaitForDialog(form);
        await Task.Delay(1500);
        Shot(form, "combine-save", dialog);
        PostMessage(dialog, WM_COMMAND, IDOK, 0);
        var combineSave = dialog;
        for (int i = 0; i < 100 && (dialog = FindDialog(form)) == combineSave || dialog == IntPtr.Zero; i++)
            await Task.Delay(100);
        await Task.Delay(600);
        Shot(form, "combine-complete", dialog);
        PostMessage(dialog, WM_COMMAND, IDNO, 0);
        await WaitForNoDialog(form);
        Log($"combined outputs={string.Join(",", Directory.GetFiles(folder, "*.hl7").Select(Path.GetFileName))}");

        // The same folder again: everything in it now has an HL7.
        form.LoadFile(folder);
        await Task.Delay(600);
        Shot(form, "folder-done");
    }

    /// <summary>
    /// Closes the Start menu if it is open and takes the foreground. A process started by the task scheduler is not
    /// allowed to take the foreground on its own, so the form is activated the way a user would: by a click on its
    /// title bar.
    /// </summary>
    private static async Task BringToFront(Form form)
    {
        await Task.Delay(500);
        for (int attempt = 0; attempt < 5 && GetForegroundWindow() != form.Handle; attempt++)
        {
            Tap(VK_ESCAPE);
            await Task.Delay(400);
            SetCursorPos(form.Left + form.Width / 2, form.Top + 14);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
            await Task.Delay(600);
        }
        // Park the pointer where it hovers over nothing in the shots.
        SetCursorPos(Screen.PrimaryScreen!.Bounds.Right - 4, Screen.PrimaryScreen.Bounds.Height / 2);
        Log($"foreground={(GetForegroundWindow() == form.Handle ? "form" : Title(GetForegroundWindow()))}");
        await Task.Delay(800);
    }

    private static void Tap(byte key)
    {
        keybd_event(key, 0, 0, 0);
        keybd_event(key, 0, KEYEVENTF_KEYUP, 0);
    }

    private static async Task Edit(DataGridView grid, int row, string column, string text)
    {
        grid.CurrentCell = grid.Rows[row].Cells[column];
        grid.BeginEdit(true);
        grid.EditingControl!.Text = text;
        // Committed with the Enter key, so the grid validates the value as it does for a user.
        Tap(VK_RETURN);
        await Task.Delay(400);
        grid.CurrentCell = grid.Rows[row].Cells[column];
        Log($"edit {column} row {row}: cell now '{grid.Rows[row].Cells[column].Value}'");
    }

    private static void Shot(Form form, string name, IntPtr dialog = default)
    {
        Application.DoEvents();
        var rect = FrameBounds(form.Handle);
        if (dialog != IntPtr.Zero) rect = Rectangle.Union(rect, FrameBounds(dialog));
        rect.Intersect(Screen.PrimaryScreen!.Bounds);

        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
        bitmap.Save(Path.Combine(_outDir, $"{name}-light.png"), ImageFormat.Png);
        Log($"{name}: {rect} dialog={(dialog != IntPtr.Zero ? Title(dialog) : "-")}");
    }

    private static async Task<IntPtr> WaitForDialog(Form form)
    {
        for (int i = 0; i < 100; i++)
        {
            var dialog = FindDialog(form);
            if (dialog != IntPtr.Zero) return dialog;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("No dialog appeared");
    }

    private static async Task WaitForNoDialog(Form form)
    {
        for (int i = 0; i < 100 && FindDialog(form) != IntPtr.Zero; i++)
            await Task.Delay(100);
        await Task.Delay(300);
    }

    /// <summary>The visible dialog-class window of this process, if one is open.</summary>
    private static IntPtr FindDialog(Form form)
    {
        var found = IntPtr.Zero;
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            if (hwnd == form.Handle || !IsWindowVisible(hwnd)) return true;
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString() != "#32770") return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static string Title(IntPtr hwnd)
    {
        var text = new StringBuilder(128);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static Rectangle FrameBounds(IntPtr hwnd)
    {
        DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>());
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static void Log(string message) => _log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");

    private sealed class NoLogger : IParratLogger
    {
        public void Initialize() { }
        public void Log(string level, string message, string? action = null, string? errorDetails = null) { }
        public void LogError(string message, string action, Exception? exception = null) => Program.Log($"app error: {message} {exception?.Message}");
        public void Close() { }
        public void Dispose() { }
    }

    private const byte VK_ESCAPE = 0x1B, VK_RETURN = 0x0D;
    private const uint KEYEVENTF_KEYUP = 2, MOUSEEVENTF_LEFTDOWN = 2, MOUSEEVENTF_LEFTUP = 4;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, WM_CLOSE = 0x0010, WM_COMMAND = 0x0111, IDOK = 1, IDYES = 6, IDNO = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
