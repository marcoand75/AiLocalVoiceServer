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
    private readonly WebView2 webView = new() { Dock = DockStyle.Fill };
    private Process? serverProcess;
    private string? serverExe;
    private readonly string url = "http://localhost:17500/";

    public MainForm()
    {
        Text = "AiLocalVoiceServer — Launcher";
        Width = 1280;
        Height = 800;
        StartPosition = FormStartPosition.CenterScreen;

        var toolbar = new ToolStrip();
        var btnStart = new ToolStripButton("Avvia server");
        var btnStop = new ToolStripButton("Arresta server");
        var status = new ToolStripLabel("Pronto");
        btnStart.Click += (_, _) => StartServer(status);
        btnStop.Click += (_, _) => StopServer(status);
        toolbar.Items.Add(btnStart);
        toolbar.Items.Add(btnStop);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(status);

        Controls.Add(webView);
        Controls.Add(toolbar);
        toolbar.BringToFront();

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
        // try to find server exe next to launcher or in the build output
        var candidates = new[]
        {
            @"E:\Projects\AiLocalVoiceServer\AiLocalVoiceServer\bin\Release\net10.0\AiLocalVoiceServer.exe",
            Path.Combine(dir, "AiLocalVoiceServer.exe"),
        };
        serverExe = candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        File.AppendAllText(@"%LOCALAPPDATA%\AppData\Local\Temp\opencode\launcher2.log", $"found: {serverExe}, exists: {File.Exists(serverExe)}\n");
        if (!File.Exists(serverExe)) { status.Text = "Server exe non trovato"; File.AppendAllText(@"%LOCALAPPDATA%\AppData\Local\Temp\opencode\launcher2.log", "NOT FOUND\n"); return; }
        var psi = new ProcessStartInfo(serverExe)
        {
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            UseShellExecute = true,
            CreateNoWindow = false,
        };
        serverProcess = Process.Start(psi);
        File.AppendAllText(@"%LOCALAPPDATA%\AppData\Local\Temp\opencode\launcher2.log", $"started pid={serverProcess?.Id}\n");
        status.Text = "Server in avvio...";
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
