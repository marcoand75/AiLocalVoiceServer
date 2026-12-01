using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Announces this server on the local network with mDNS/DNS-SD (the same
/// protocol as AirPlay / Chromecast) so that clients (for example the ESP32)
/// can discover the IP, the port and the device name in operation without
/// any fixed configuration.
///
/// It is self-contained: it binds to the mDNS multicast group
/// (224.0.0.251:5353) and (a) periodically re-sends the announcement,
/// (b) answers queries for the announced service, and on shutdown
/// (c) sends a "goodbye" (records with TTL=0).
///
/// A failure of the announcement does not block the server: if the socket
/// cannot be opened (e.g. a system mDNS responder with strict lock, or no
/// network interface), it is logged and the HTTP server remains fully functional.
/// </summary>
public class ServiceDiscoveryAnnouncer : BackgroundService
{
    /// <summary>The announced service type (browsed by clients).</summary>
    public const string ServiceType = "_ailocalvoiceserver._tcp";

    private readonly IConfiguration _config;
    private readonly ILogger<ServiceDiscoveryAnnouncer> _log;

    // Announcement state (rebuilt when the IP changes).
    private string _instance = "";
    private string _deviceName = "";
    private int _port = 17500;
    private string _version = "0.0.0";

    private Socket? _socket;
    private Timer? _announceTimer;
    private IPAddress? _advertisedIp;
    private bool _goodbyeSent;

    private const int MdnsPort = 5353;
    private static readonly IPAddress MulticastGroup = IPAddress.Parse("224.0.0.251");

    public ServiceDiscoveryAnnouncer(IConfiguration config, ILogger<ServiceDiscoveryAnnouncer> log)
    {
        _config = config;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A failure of the announcement must NEVER take the HTTP server down:
        // by default a hosted service that throws stops the whole host.
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: announcement stopped (HTTP server keeps running)");
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var announce = _config.GetSection("Server:Announce");
        if (announce["Enabled"] is "false" or "0")
        {
            _log.LogInformation("mDNS: announcement disabled by Server:Announce:Enabled");
            return;
        }

        _port = int.TryParse(_config["Server:Port"], out var p) ? p : 17500;
        _version = AppVersion.Value;
        // Human-readable device name in the TXT record; the DNS-SD instance
        // name must be a clean single label, so it is sanitised separately.
        _deviceName = announce["Name"] is { Length: > 0 } n ? n : Environment.MachineName;
        _instance = SanitizeInstanceName(_deviceName);

        _advertisedIp = ResolveAdvertisedIp(_config["Server:Host"]);
        if (_advertisedIp == null)
        {
            _log.LogWarning("mDNS: no LAN IPv4 address found; not announcing");
            return;
        }

        try
        {
            _socket = CreateMulticastSocket();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: could not open the multicast socket; announcement disabled");
            return;
        }

        // Initial burst, then a keepalive roughly every 15 seconds (RFC 6762 TTL refresh).
        _announceTimer = new Timer(_ => Announce(), null, Timeout.Infinite, Timeout.Infinite);
        Announce();
        _announceTimer.Change(1000, 10_000);
        _log.LogInformation(
            "mDNS: announcing {Instance}.{Type} on {Ip}:{Port} (multicast 224.0.0.251:{MdnsPort})",
            _instance, ServiceType, _advertisedIp, _port, MdnsPort);

        try
        {
            await ReceiveLoop(stoppingToken);
        }
        finally
        {
            // Goodbye so that the client forgets the service.
            if (!_goodbyeSent)
            {
                _goodbyeSent = true;
                Announce(goodbye: true);
            }

            _announceTimer?.Dispose();
            _socket?.Dispose();
            _socket = null;
        }

        _log.LogInformation("mDNS: announcement stopped");
    }

    /// <summary>The loopback address does not mean anything to the client.</summary>
    private static IPAddress? ResolveAdvertisedIp(string? host)
    {
        // An explicitly bound, non-loopback, non-"any" IPv4 is advertised as-is.
        // (The `out var` is declared on its own so that the follow-up checks
        // live in a block where definite-assignment is clean.)
        if (!string.IsNullOrWhiteSpace(host) && IPAddress.TryParse(host, out var candidate))
        {
            if (candidate != null
                && candidate.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.IsLoopback(candidate)
                && !candidate.Equals(IPAddress.Any))
            {
                return candidate;
            }
        }

        // Pick the outbound LAN IPv4 (the first up, non-loopback interface).
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            var ip = nic.GetIPProperties().UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork
                             && !IPAddress.IsLoopback(u.Address))
                .Select(u => u.Address)
                .FirstOrDefault();
            if (ip != null) return ip;
        }
        return null;
    }

    private static Socket CreateMulticastSocket()
    {
        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

        sock.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

        // Join the mDNS group on the default interface and let announcements
        // hop two routers so that the ESP32 sees them.
        sock.SetSocketOption(
            SocketOptionLevel.IP, SocketOptionName.AddMembership,
            new MulticastOption(MulticastGroup, 0));
        sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        return sock;
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        var buffer = new byte[512];
        while (!ct.IsCancellationRequested && _socket != null)
        {
            int read;
            try
            {
                read = await _socket.ReceiveAsync(
                    new Memory<byte>(buffer), SocketFlags.None, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break; // socket closed
            }
            catch (ObjectDisposedException)
            {
                break; // shutting down
            }

            if (read <= 0) break;

            // mDNS queries are small and sparse: a single pass over the questions
            // is enough. Reply with a full announcement when the query names the
            // announced service.
            var question = ParseQuestion(buffer, read);
            if (Relevant(question))
            {
                Announce();
            }
        }
    }

    /// <summary>Sends the announcement: an mDNS response (with 0 questions)
    /// containing the 4 records PTR/SRV/TXT/A of the service.</summary>
    private void Announce(bool goodbye = false)
    {
        if (_socket == null || _advertisedIp == null) return;
        var packet = BuildResponse(goodbye ? 0u : ServiceTtlSeconds, goodbye ? 0u : HostTtlSeconds);
        try
        {
            _socket.SendTo(packet, new IPEndPoint(MulticastGroup, MdnsPort));
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "mDNS: failed to send announcement");
        }
    }

    // ------------------------------------------------------------------
    // Wire format
    // ------------------------------------------------------------------

    private const uint ServiceTtlSeconds = 4500;  // 75 minutes: PTR/SRV/TXT
    private const uint HostTtlSeconds = 120;      // 2 minutes: host A

    /// <summary>
    /// Response message: header + 4 records (PTR, SRV, TXT, A) in the
    /// <c>Answers</c> section. The domain names are encoded with the
    /// length-prefixed labels of RFC 1035.
    /// </summary>
    private byte[] BuildResponse(uint serviceTtl, uint hostTtl)
    {
        var serviceFqdn = ServiceType + ".local";
        var instanceFqdn = $"{_instance}.{ServiceType}.local";
        var hostFqdn = $"{_instance}.local";

        var ptr = BuildRecord(EncodeName(serviceFqdn), 12, 1, serviceTtl, EncodeName(instanceFqdn));
        var srvData = new List<byte>();
        srvData.AddRange(U16(0));            // priority
        srvData.AddRange(U16(0));            // weight
        srvData.AddRange(U16((ushort)_port));
        srvData.AddRange(EncodeName(hostFqdn));
        var srv = BuildRecord(EncodeName(instanceFqdn), 33, 1, serviceTtl, srvData.ToArray());

        var txtStrings = new List<string>
        {
            $"name={_deviceName}",
            $"port={_port}",
            $"ip={_advertisedIp!}",
            $"version={_version}",
            "platform=windows",
            $"api=http://{_advertisedIp}:{_port}",
            "endpoints=chat,stt,tts"
        };
        var txtData = new List<byte>();
        foreach (var s in txtStrings)
        {
            var b = Encoding.UTF8.GetBytes(s);
            if (b.Length > 255) b = Encoding.UTF8.GetBytes(s[..255]);
            txtData.Add((byte)b.Length);
            txtData.AddRange(b);
        }
        var txt = BuildRecord(EncodeName(instanceFqdn), 16, 1, serviceTtl, txtData.ToArray());

        var aData = _advertisedIp!.GetAddressBytes().Take(4).ToArray();
        var a = BuildRecord(EncodeName(hostFqdn), 1, 1, hostTtl, aData);

        using var ms = new MemoryStream();
        // 12-byte DNS header: ID, FLAGS (QR|AA), QDCOUNT, ANCOUNT, NSCOUNT, ARCOUNT.
        ms.Write(U16(0));     // ID = 0
        ms.Write(U16(0x84));  // FLAGS: QR=1 (response), AA=1 (authoritative)
        ms.Write(U16(0));     // QDCOUNT = 0 (pure response / announcement)
        ms.Write(U16(4));     // ANCOUNT
        ms.Write(U16(0));     // NSCOUNT
        ms.Write(U16(0));     // ARCOUNT
        foreach (var r in new[] { ptr, srv, txt, a }) ms.Write(r, 0, r.Length);
        return ms.ToArray();
    }

    private static byte[] BuildRecord(byte[] name, int type, int dnsClass, uint ttl, byte[] rdata)
    {
        using var ms = new MemoryStream();
        ms.Write(name);
        ms.Write(U16(type));
        ms.Write(U16(dnsClass));
        ms.Write(ttl.BigEndian32());
        ms.Write(U16(rdata.Length));
        ms.Write(rdata);
        return ms.ToArray();
    }

    /// <summary>Decodes only the <c>QNAME</c> of the first question of the packet
    /// (the case that interests the announcer).</summary>
    private static string ParseQuestion(byte[] buf, int len)
    {
        if (len < 12) return "";
        var qdcount = (buf[4] << 8) | buf[5];
        if (qdcount == 0 || len < 12) return "";
        var off = 12;
        var sb = new StringBuilder();
        while (off < len && buf[off] != 0)
        {
            var labelLen = buf[off++];
            if (off + labelLen > len) break;
            sb.Append(Encoding.ASCII.GetString(buf, off, labelLen));
            sb.Append('.');
            off += labelLen;
        }
        return sb.ToString().TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>Whether this query concerns the service being announced.</summary>
    private bool Relevant(string questionName)
    {
        if (questionName.Length == 0) return false;
        var t = ServiceType.ToLowerInvariant();
        return questionName == t + ".local"
            || questionName.Contains($"{_instance}.{t}", StringComparison.OrdinalIgnoreCase)
            || questionName == $"{_instance}.local"
            || questionName == _instance;
    }

    /// <summary>Instance name: lowercase, no characters that would make the FQDN
    /// ambiguous (dot, space, underscore are replaced with a dash).</summary>
    internal static string SanitizeInstanceName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ailocalvoiceserver";
        var cleaned = raw.Trim().ToLowerInvariant()
            .Replace(" ", "-").Replace(".", "-").Replace("_", "-").Replace("/", "-").Replace("\\", "-");
        // keep only alphanumerics and dashes, cap at 60 chars (label limit).
        var kept = new StringBuilder(60);
        foreach (var c in cleaned)
        {
            if (char.IsLetterOrDigit(c) || c == '-') kept.Append(c);
            if (kept.Length >= 60) break;
        }
        var name = kept.ToString().Trim('-');
        return name.Length > 0 ? name : "ailocalvoiceserver";
    }

    // little helpers
    private static byte[] U16(int v)
    {
        return new byte[] { (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF) };
    }

    private static byte[] EncodeName(string fqdn)
    {
        using var ms = new MemoryStream();
        foreach (var label in fqdn.Split('.'))
        {
            if (label.Length == 0) continue;
            var b = Encoding.UTF8.GetBytes(label);
            if (b.Length > 63) b = b[..63];
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.WriteByte(0);
        return ms.ToArray();
    }
}

file static class MdnsExtensions
{
    /// <summary>uint32 big-endian (TTL on the wire).</summary>
    public static byte[] BigEndian32(this uint v)
    {
        return new byte[]
        {
            (byte)((v >> 24) & 0xFF),
            (byte)((v >> 16) & 0xFF),
            (byte)((v >> 8) & 0xFF),
            (byte)(v & 0xFF),
        };
    }
}
