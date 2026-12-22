using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Parrat.Core.Interfaces;
using Parrat.Core.Services;
using Parrat.UI.Forms;

// Captures every state of the Split Specimens preview as a PNG.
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

        // A flat backdrop in the canvas colour, so the rounded window corners blend into the canvas. It is also the
        // main window, so the preview can close itself after writing without ending the run.
        var backdrop = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            BackColor = Backdrop,
            StartPosition = FormStartPosition.Manual,
            Bounds = Screen.PrimaryScreen!.Bounds,
            ShowInTaskbar = false
        };
        backdrop.Shown += async (_, _) =>
        {
            try { await Run(samples); Log("done"); }
            catch (Exception ex) { Log("FAILED: " + ex); }
            finally { File.WriteAllText(Path.Combine(_outDir, "finished.txt"), "finished"); Application.Exit(); }
        };
        Application.Run(backdrop);
    }

    private static async Task Run(string samples)
    {
        var source = Path.Combine(samples, "derm-synthetic.hl7");
        foreach (var old in Directory.GetFiles(samples, "*_by_specimen.hl7")) File.Delete(old);

        var files = new Hl7FileService(new Hl7Parser());
        var service = new SpecimenSplitService();
        var form = new SplitSpecimensForm(service, files.LoadHl7File(source), source, new NoLogger());
        form.Show();
        // Clear of the VM's activation watermark at the bottom right of the screen.
        form.Bounds = new Rectangle(0, 0, 1300, 760);
        Log($"dpi={form.DeviceDpi} form={form.Bounds} screen={Screen.PrimaryScreen!.Bounds}");
        await BringToFront(form);

        var next = (Button)form.Controls.Find("btnNext", true)[0];
        var show = (ComboBox)form.Controls.Find("cmbShow", true)[0];
        var write = (Button)form.Controls.Find("btnWrite", true)[0];

        // One shot per sample report, stepping with Next as a user would.
        foreach (var name in new[] { "split", "single", "no-site", "orc-each", "no-dx", "six", "trailing" })
        {
            await Task.Delay(500);
            Shot(form, name);
            next.PerformClick();
        }

        // The last two: one specimen (skipped), then APDerm's procedure-first site lines.
        next.PerformClick();
        await Task.Delay(500);
        Shot(form, "apderm");

        show.SelectedIndex = 2;
        await Task.Delay(500);
        Shot(form, "kept-whole");
        show.SelectedIndex = 0;
        await Task.Delay(300);

        form.BeginInvoke(() => write.PerformClick());
        var dialog = await WaitForDialog(form);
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
        for (int i = 0; i < 50 && form.Visible; i++) await Task.Delay(100);

        // The file just written, opened again: nothing left to split.
        var written = Directory.GetFiles(samples, "*_by_specimen.hl7").Single();
        Log($"written={Path.GetFileName(written)} messages={files.LoadHl7File(written).Count}");
        using var again = new SplitSpecimensForm(service, files.LoadHl7File(written), written, new NoLogger());
        again.Show();
        again.Bounds = new Rectangle(0, 0, 1300, 760);
        await BringToFront(again);
        await Task.Delay(500);
        Shot(again, "already-split");
        again.Close();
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
