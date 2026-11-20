using System.Diagnostics;
using System.Net.Http;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace AiLocalVoiceServer.Launcher;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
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
        var btnStart = new ToolStripButton("Avvia server");
        var btnStop = new ToolStripButton("Arresta server");
        var status = new ToolStripLabel("Pronto");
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
        // 1) the exe next to the launcher, 2) the shared Release output, 3) the dev path
        var candidates = new[]
        {
            Path.Combine(dir, "AiLocalVoiceServer.exe"),
            Path.GetFullPath(Path.Combine(dir, "..", "..", "..", "AiLocalVoiceServer", "bin", "Release", "net10.0", "AiLocalVoiceServer.exe")),
            @"E:\Projects\AiLocalVoiceServer\AiLocalVoiceServer\bin\Release\net10.0\AiLocalVoiceServer.exe",
        };
        serverExe = candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        if (!File.Exists(serverExe))
        {
            status.Text = "Server exe non trovato";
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
            status.Text = $"Server non avviato: {ex.Message}";
            return;
        }

        if (serverProcess == null)
        {
            status.Text = "Server non avviato";
            return;
        }

        serverProcess.OutputDataReceived += (_, e) => AppendLog(logPath, e.Data);
        serverProcess.ErrorDataReceived += (_, e) => AppendLog(logPath, e.Data);
        serverProcess.BeginOutputReadLine();
        serverProcess.BeginErrorReadLine();

        status.Text = $"Server in avvio... (log: {logPath})";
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
        status.Text = "Server arrestato";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        StopServer(new ToolStripLabel());
        base.OnFormClosing(e);
    }
}