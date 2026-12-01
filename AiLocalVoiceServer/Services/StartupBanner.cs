using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Prints a colourful banner on startup, once the engines are loaded, with the
/// access and control URLs (dashboard, OpenAI-compatible API, health, info).
/// Colours use <see cref="Console.ForegroundColor"/> so it renders on the plain
/// Windows console too; if the output is redirected (a log file) the text is
/// still readable. Any failure is swallowed: the banner must never break startup.
/// </summary>
internal static class StartupBanner
{
    public static void Print(int port, string? bindHost)
    {
        try
        {
            var loopback = $"http://127.0.0.1:{port}/";
            var lanIp = LanIpv4();
            var lanBase = lanIp != null ? $"http://{lanIp}:{port}/" : null;
            var lanReachable = IsLanReachable(bindHost);

            var rows = new List<(string Label, string Url)>
            {
                ("Dashboard / controllo", loopback),
            };
            if (lanBase != null)
            {
                rows.Add(("Dashboard (LAN)", lanBase));
                rows.Add(("API OpenAI", lanBase + "v1"));
                rows.Add(("Stato (health)", lanBase + "health"));
                rows.Add(("Info servizio", lanBase + "api/info"));
            }

            var title = $"AiLocalVoiceServer  v{AppVersion.Value}   -   PRONTO";
            var labelWidth = rows.Max(r => r.Label.Length);
            var urlWidth = rows.Max(r => r.Url.Length);
            var bodyWidth = labelWidth + 3 + urlWidth;

            var notes = new List<string>
            {
                $"mDNS: _ailocalvoiceserver._tcp   (device: {Sanitize(Environment.MachineName)})",
                "Arresta il server con Ctrl+C",
            };
            if (!lanReachable)
            {
                notes.Add("LAN non raggiungibile: imposta Server:Host = \"0.0.0.0\"");
            }

            var inner = Math.Max(Math.Max(title.Length, bodyWidth), notes.Max(n => n.Length)) + 2;
            var border = "+" + new string('-', inner) + "+";
            var blank = "|" + new string(' ', inner) + "|";

            Border(border);
            Border(blank);
            TitleLine(title, inner);
            Border(blank);
            Border(border);
            foreach (var (label, url) in rows)
            {
                LinkRow(label, url, labelWidth, inner);
            }
            Border(border);
            Border(blank);
            foreach (var note in notes)
            {
                NoteLine(note, inner);
            }
            Border(blank);
            Border(border);
            Console.WriteLine();
        }
        catch
        {
            // never let the banner break startup
        }
    }

    private static void Border(string text) => WriteColored(text, ConsoleColor.DarkCyan);

    private static void TitleLine(string title, int inner)
    {
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write("| ");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write(title);
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write(new string(' ', Math.Max(0, inner - 2 - title.Length)));
        Console.Write(" |");
        Console.WriteLine();
        Console.ForegroundColor = prev;
    }

    private static void LinkRow(string label, string url, int labelWidth, int inner)
    {
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write("| ");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write(label.PadRight(labelWidth));
        Console.Write("   ");
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write(url);
        var used = 2 + labelWidth + 3 + url.Length;
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write(new string(' ', Math.Max(0, inner - used)));
        Console.Write(" |");
        Console.WriteLine();
        Console.ForegroundColor = prev;
    }

    private static void NoteLine(string note, int inner)
    {
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write("| ");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(note);
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write(new string(' ', Math.Max(0, inner - 2 - note.Length)));
        Console.Write(" |");
        Console.WriteLine();
        Console.ForegroundColor = prev;
    }

    private static void WriteColored(string text, ConsoleColor color)
    {
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ForegroundColor = prev;
    }

    /// <summary>Whether a client on the LAN can actually reach the server: a
    /// loopback bind serves only this machine.</summary>
    private static bool IsLanReachable(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return false;
        if (IPAddress.TryParse(host, out var ip)) return !IPAddress.IsLoopback(ip);
        return true;
    }

    private static string? LanIpv4()
    {
        try
        {
            foreach (var nif in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nif.OperationalStatus != OperationalStatus.Up
                    || nif.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in nif.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork
                        && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch
        {
            // no usable interface
        }
        return null;
    }

    private static string Sanitize(string raw) =>
        raw.Trim().ToLowerInvariant().Replace(" ", "-").Replace(".", "-");
}
