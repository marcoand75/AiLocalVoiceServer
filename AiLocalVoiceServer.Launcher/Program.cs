using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace AiLocalVoiceServer.Launcher;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        Lang.Load(ReadUiLanguage());
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    /// <summary>
    /// The language of the dashboard (Ui:Language in the local settings file).
    /// The same JSON files are embedded in the launcher, so the two stay aligned
    /// without a network call.
    /// </summary>
    private static string? ReadUiLanguage()
    {
        try
        {
            // The old variable and the old folder are still read: an installation made
            // before the rebrand keeps its language.
            var path = Environment.GetEnvironmentVariable("AILOCALVOICESERVER_SETTINGS_PATH");
            if (string.IsNullOrWhiteSpace(path))
                path = Environment.GetEnvironmentVariable("AILOCALSERVER_SETTINGS_PATH");
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AiLocalVoiceServer", "settings.json");

            if (!File.Exists(path))
            {
                var legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AiLocalServer", "settings.json");
                if (!File.Exists(legacy)) return null;
                path = legacy;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("ui", out var ui)
                && ui.TryGetProperty("language", out var language))
                return language.GetString();
        }
        catch { /* a missing or corrupt file: the default language wins */ }

        return null;
    }
}

/// <summary>The launcher is translated with the same JSON files as the dashboard.</summary>
internal static class Lang
{
    private static Dictionary<string, string> _it = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _en = new(StringComparer.Ordinal);

    /// <summary>it (default) or en.</summary>
    public static string Code { get; private set; } = "it";

    public static void Load(string? code)
    {
        Code = string.Equals(code, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "it";
        _it = Read("it");
        _en = Read("en");
    }

    private static Dictionary<string, string> Read(string code)
    {
        try
        {
            var asm = typeof(Lang).Assembly;
            using var stream = asm.GetManifestResourceStream($"i18n-{code}.json");
            if (stream == null) return new(StringComparer.Ordinal);
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd())
                ?? new(StringComparer.Ordinal);
        }
        catch { return new(StringComparer.Ordinal); }
    }

    /// <summary>The translation, with the Italian one as fallback and then the given default.</summary>
    public static string T(string key, string fallback = "")
    {
        var primary = Code == "en" ? _en : _it;
        if (primary.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value)) return value;
        if (Code != "it" && _it.TryGetValue(key, out var italian)) return italian;
        return fallback;
    }
}

public class MainForm : Form
{
    private readonly WebView2 webView = new();
    private Process? serverProcess;
    private string? serverExe;
    private readonly string url = "http://localhost:17500/";

    public MainForm()
    {
        Text = "AiLocalVoiceServer — Launcher";
        Width = 1280;
        Height = 800;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(900, 600);

        var toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        var btnStart = new ToolStripButton(Lang.T("action.startServer", "Avvia server"));
        var btnStop = new ToolStripButton(Lang.T("action.stopServer", "Arresta server"));
        var status = new ToolStripLabel(Lang.T("launcher.ready", "Pronto"));
        btnStart.Click += (_, _) => StartServer(status);
        btnStop.Click += (_, _) => StopServer(status);
        toolbar.Items.Add(btnStart);
        toolbar.Items.Add(btnStop);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(status);

        // The dashboard must stay BELOW the buttons: a plain Dock=Fill WebView2 is
        // positioned before the toolbar exists and ends up hidden under it. A two-row
        // table layout makes the split explicit and keeps it correct on every resize.
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        webView.Dock = DockStyle.Fill;
        // A little air below the buttons: the dashboard must never touch the toolbar.
        webView.Margin = new Padding(0, 6, 0, 0);
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(webView, 0, 1);
        Controls.Add(layout);

        StartServer(status);
        _ = InitWebViewAsync();
    }

    private async Task InitWebViewAsync()
    {
        await webView.EnsureCoreWebView2Async(null);
        // wait for server readiness
        using var http = new HttpClient();
        for (int i = 0; i < 60; i++)
        {
            try
            {
                var r = await http.GetAsync(url);
                if (r.IsSuccessStatusCode) break;
            }
            catch { }
            await Task.Delay(1000);
        }
        webView.CoreWebView2.Navigate(url);
    }

    private void StartServer(ToolStripLabel status)
    {
        if (serverProcess != null && !serverProcess.HasExited) return;
        var dir = AppContext.BaseDirectory;
        // 1) the exe next to the launcher, 2) the shared Release output,
        // 3) the development build found by walking up to the repository root.
        var candidates = new List<string>
        {
            Path.Combine(dir, "AiLocalVoiceServer.exe"),
            Path.GetFullPath(Path.Combine(dir, "..", "..", "..", "AiLocalVoiceServer", "bin", "Release", "net10.0", "AiLocalVoiceServer.exe")),
        };
        for (var probe = new DirectoryInfo(dir); probe != null; probe = probe.Parent)
        {
            var dev = Path.Combine(probe.FullName, "AiLocalVoiceServer", "bin", "Release", "net10.0", "AiLocalVoiceServer.exe");
            if (File.Exists(dev)) { candidates.Add(dev); break; }
        }
        serverExe = candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        if (!File.Exists(serverExe))
        {
            status.Text = Lang.T("launcher.exeNotFound", "Server exe non trovato");
            return;
        }

        // The server is a console application: with UseShellExecute and a visible window
        // Windows shows a prompt behind the dashboard. It is started hidden instead, and
        // its output is drained to a log file so nothing is lost (and the pipe cannot fill).
        var logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AiLocalVoiceServer", "server.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var psi = new ProcessStartInfo(serverExe)
        {
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            serverProcess = Process.Start(psi);
        }
        catch (Exception ex)
        {
            status.Text = Lang.T("launcher.failed", "Server non avviato: {error}").Replace("{error}", ex.Message);
            return;
        }

        if (serverProcess == null)
        {
            status.Text = Lang.T("launcher.failedShort", "Server non avviato");
            return;
        }

        serverProcess.OutputDataReceived += (_, e) => AppendLog(logPath, e.Data);
        serverProcess.ErrorDataReceived += (_, e) => AppendLog(logPath, e.Data);
        serverProcess.BeginOutputReadLine();
        serverProcess.BeginErrorReadLine();

        status.Text = Lang.T("launcher.starting", "Server in avvio... (log: {path})").Replace("{path}", logPath);
    }

    private static readonly object LogLock = new();

    /// <summary>Appends one line to the server log, keeping it under 2 MB.</summary>
    private static void AppendLog(string path, string? line)
    {
        if (line == null) return;
        lock (LogLock)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 2 * 1024 * 1024)
                {
                    // Keep the tail: the beginning is the oldest part and the least useful.
                    var tail = File.ReadLines(path).TakeLast(2000).ToList();
                    File.WriteAllLines(path, tail);
                }
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* the log must never break the launcher */ }
        }
    }

    private void StopServer(ToolStripLabel status)
    {
        try { if (serverProcess != null && !serverProcess.HasExited) serverProcess.Kill(entireProcessTree: true); } catch { }
        serverProcess = null;
        status.Text = Lang.T("launcher.stopped", "Server arrestato");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        StopServer(new ToolStripLabel());
        base.OnFormClosing(e);
    }
}