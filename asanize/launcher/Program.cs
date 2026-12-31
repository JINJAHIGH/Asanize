using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Asanize")]
[assembly: AssemblyProduct("Asanize")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// This executable stays alive as the owner of every application window.
// Keep the entry point contract stable across releases of the managed host.
internal static class LaunchProgram
{
    delegate bool RunHost(string[] args, Func<Task<bool>> ready);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [STAThread]
    static int Main(string[] args)
    {
        try {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool test = Array.IndexOf(args, "--test-mode") >= 0;
            string scope = test ? "Test" : "Main";
            bool first;
            using (var gate = new Mutex(false, @"Local\Asanize-Launcher-" + scope, out first)) {
                EventWaitHandle show;
                if (EventWaitHandle.TryOpenExisting(@"Local\Asanize-Show-" + scope, out show)) {
                    using (show) show.Set();
                    return 0;
                }
                if (!first) return 0;
                if (!RunLatest(args)) return Environment.ExitCode;
            }
            // The host has closed all windows and released its instance mutex.
            // A new process can now load a newer assembly from the same share.
            var start = new ProcessStartInfo(Application.ExecutablePath, test ? "--test-mode" : "") {
                UseShellExecute = false, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };
            Process.Start(start).Dispose();
            return 0;
        } catch (Exception error) {
            MessageBox.Show("Asanizeを起動できません。リリース先の接続、最新版のファイルと実行権限を確認してください。\n" +
                error.Message, "Asanize", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static bool RunLatest(string[] args)
    {
        // A separate STA keeps the flower moving during synchronous network I/O
        // and WebView2 setup. The browser runs on the launcher's main STA.
        var intro = new LaunchIntro();
        var thread = new Thread(intro.Show) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try {
            string folder;
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("release.txt")))
                folder = reader.ReadToEnd();
            var file = ReleaseFiles.Latest(folder);
            if (file == null) throw new FileNotFoundException("Asanize_vX.Y.Z.exe が見つかりません。");

            Assembly assembly;
            try { assembly = Assembly.LoadFrom(file.FullName); }
            catch (BadImageFormatException) {
                throw new InvalidDataException("このランチャーには 0.6.24 以降の配布用本体が必要です。");
            }
            var run = (RunHost)Delegate.CreateDelegate(typeof(RunHost), assembly.GetType("Program", true), "RunInLauncher");
            return run(args, intro.Finish);
        } finally {
            // Also release the splash if the host exits before it can signal readiness.
            intro.Finish().GetAwaiter().GetResult();
        }
    }
}

internal sealed class LaunchIntro
{
    readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<bool> handoff = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<bool> Finish()
    {
        ready.TrySetResult(true);
        return handoff.Task;
    }

    internal void Show()
    {
        bool activateBrowser = true;
        try {
            bool dark = SystemTheme.Dark;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            using (var icon = new Icon(stream))
            using (var form = new Form {
                Text = "Asanize", Icon = icon, StartPosition = FormStartPosition.CenterScreen,
                AutoScaleMode = AutoScaleMode.Dpi,
                Size = new Size(1150, 820), FormBorderStyle = FormBorderStyle.None,
                BackColor = dark ? Color.Black : Color.White, TopMost = true
            }) {
                var flower = new OpeningAnimation(dark, true);
                form.HandleCreated += delegate { OpeningAnimation.SetBorder(form.Handle, false); };
                form.Controls.Add(flower);
                form.Shown += async delegate {
                    // Raise just once. Other applications can cover the splash
                    // immediately, even while the release share is still loading.
                    try { form.Activate(); }
                    finally { form.TopMost = false; }
                    bool switchedAway = false;
                    form.Deactivate += delegate { switchedAway = true; };
                    form.Activated += delegate { switchedAway = false; };
                    await ready.Task;
                    if (form.IsDisposed) return;
                    await flower.Finish();
                    if (form.IsDisposed || form.Disposing) return;
                    var domain = AppDomain.CurrentDomain;
                    if (flower.DraggedLocation.HasValue)
                        domain.SetData(OpeningAnimation.LocationKey, flower.DraggedLocation.Value);
                    activateBrowser = !switchedAway && form.WindowState != FormWindowState.Minimized;
                    // Older hosts and startup errors do not promise a browser window.
                    var shown = domain.GetData(OpeningAnimation.BrowserShownKey) as Task;
                    if (shown != null) {
                        domain.SetData(OpeningAnimation.WindowKey, form.Handle);
                        handoff.TrySetResult(activateBrowser);
                        await shown;
                    }
                    if (!form.IsDisposed) form.Close();
                };
                Application.Run(form);
            }
        } catch (Exception error) {
            // Cosmetic failure must not terminate a healthy browser on the other STA.
            Debug.WriteLine(error);
        } finally { handoff.TrySetResult(activateBrowser); }
    }
}
