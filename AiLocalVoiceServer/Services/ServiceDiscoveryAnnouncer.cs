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
    /// <remarks>
    /// The label of a DNS-SD service type can be at most 15 bytes (RFC 6763): the
    /// short name is the one that works, "ailocalvoiceserver" is 18 bytes and every
    /// real publisher (NsdManager, JmDNS, zeroconf, Avahi) refuses it.
    /// </remarks>
    public const string ServiceType = "_ailocalvoice._tcp";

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

        _advertisedIp = ResolveAdvertisedIp(_config["Server:Host"], announce["Ip"]);
        if (_advertisedIp == null)
        {
            _log.LogWarning("mDNS: no LAN IPv4 address found; not announcing");
            return;
        }

        try
        {
            _socket = CreateMulticastSocket(_advertisedIp);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: could not open the multicast socket; announcement disabled");
            return;
        }

        // Initial burst, then a keepalive roughly every 4 seconds (RFC 6762 TTL
        // refresh): the clients that browse for a few seconds always find the
        // service, even when their query cannot be answered (a PC with another
        // mDNS responder on port 5353 takes the multicast queries).
        _announceTimer = new Timer(_ => Announce(), null, Timeout.Infinite, Timeout.Infinite);
        Announce();
        _announceTimer.Change(1000, 4_000);
        _log.LogInformation(
            "mDNS: announcing {Instance}.{Type} on {Ip}:{Port} (multicast 224.0.0.251:{MdnsPort})",
            _instance, ServiceType, _advertisedIp, _port, MdnsPort);

        try
        {
            await ReceiveLoop(stoppingToken);
        }
        finally
        {
            if (!stoppingToken.IsCancellationRequested)
            {
                // The receive loop stopped (the socket is broken): the
                // announcements go on, so the clients that listen still find
                // the service, but the queries are not answered any more.
                _log.LogWarning("mDNS: the queries are not answered any more; the announcement continues");
                try
                {
                    await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // normal shutdown
                }
            }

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
    /// <remarks>
    /// The order matters on a PC with more than one adapter (Wi-Fi, Ethernet, VPN,
    /// virtual adapters): the first one is often the wrong network. The IP that is
    /// announced is, in order: the explicit <c>Server:Announce:Ip</c>, a concrete
    /// <c>Server:Host</c>, the IPv4 of the adapter that has the default gateway (the
    /// one that reaches the other devices) and finally the first up, non-loopback IPv4.
    /// </remarks>
    internal static IPAddress? ResolveAdvertisedIp(string? host, string? announceIp)
    {
        // An explicitly announced IP wins: it is the way out when the automatic
        // choice picks the wrong adapter.
        if (UsableIpv4(announceIp, out var forced) && forced != null)
        {
            return forced;
        }

        // An explicitly bound, non-loopback, non-"any" IPv4 is advertised as-is.
        // (The `out var` is declared on its own so that the follow-up checks
        // live in a block where definite-assignment is clean.)
        if (UsableIpv4(host, out var candidate) && candidate != null)
        {
            return candidate;
        }

        // The adapter with the default gateway: that is the network the other
        // devices of the LAN are on (the virtual adapters and the VPN ones have
        // no gateway, or a network of their own).
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            if (!nic.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                 && !IPAddress.IsLoopback(g.Address)
                                                                 && !g.Address.IsIPv6LinkLocal))
            {
                continue;
            }
            var ip = nic.GetIPProperties().UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork
                             && !IPAddress.IsLoopback(u.Address))
                .Select(u => u.Address)
                .FirstOrDefault();
            if (ip != null) return ip;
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

    /// <summary>An IPv4 that can be announced: not loopback, not "any".</summary>
    private static bool UsableIpv4(string? text, out IPAddress? ip)
    {
        ip = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!IPAddress.TryParse(text.Trim(), out var parsed) || parsed == null) return false;
        if (parsed.AddressFamily != AddressFamily.InterNetwork) return false;
        if (IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any)) return false;
        ip = parsed;
        return true;
    }

    private static Socket CreateMulticastSocket(IPAddress localAddress)
    {
        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        // The datagrams of the other mDNS responders of the LAN can be big: a
        // buffer that is too small makes the socket fail with WSAEMSGSIZE and
        // the packet is lost.
        sock.ReceiveBufferSize = 64 * 1024;

        sock.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

        // Join the mDNS group on the adapter of the announced IP (not on the
        // default one: on a PC with several adapters that would be another
        // network) and let announcements hop two routers so that the ESP32 sees
        // them.
        sock.SetSocketOption(
            SocketOptionLevel.IP, SocketOptionName.AddMembership,
            new MulticastOption(MulticastGroup, localAddress));
        sock.SetSocketOption(
            SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
            localAddress.GetAddressBytes());
        sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        return sock;
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        // A buffer of 9000 bytes (the biggest UDP datagram): a smaller one makes
        // the socket fail with WSAEMSGSIZE when a bigger datagram of the LAN
        // arrives, and that failure used to stop the loop for good.
        var buffer = new byte[9000];
        while (!ct.IsCancellationRequested && _socket != null)
        {
            int read;
            IPEndPoint from;
            try
            {
                // A fresh endpoint for every receive: the socket writes the
                // sender in it, and a leftover endpoint would filter the
                // packets of the other senders out.
                var received = await _socket.ReceiveFromAsync(
                    new Memory<byte>(buffer), SocketFlags.None,
                    new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
                read = received.ReceivedBytes;
                from = (IPEndPoint)received.RemoteEndPoint;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex)
            {
                // A datagram bigger than the buffer (or a reset) only loses that
                // packet: the socket is still good, so the loop goes on. The
                // other errors mean that the socket is closed for good.
                if (ex.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset
                    or SocketError.Interrupted or SocketError.WouldBlock)
                {
                    _log.LogDebug(ex, "mDNS: a packet was lost ({Error})", ex.SocketErrorCode);
                    continue;
                }
                _log.LogWarning(ex, "mDNS: the receive loop stops (the announcement continues)");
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
            var query = ParseQuery(buffer, read, from);
            if (query is { } q && Relevant(q.Name))
            {
                _log.LogDebug("mDNS: answered the query for {Question} (type {Type})", q.Name, q.Type);
                Answer(q);
            }
        }
    }

    /// <summary>Answers a query: the same records of the announcement, but with the
    /// id and the question of the query.</summary>
    /// <remarks>
    /// The QU bit of the question (the top bit of the class) asks for a UNICAST
    /// answer: the ESP-IDF sets it on every query and ignores a multicast answer
    /// to a unicast query, so the answer goes straight to the querier (RFC 6762).
    /// </remarks>
    private void Answer(Query query)
    {
        if (_socket == null || _advertisedIp == null) return;
        var packet = BuildResponse(query, goodbye: false);
        var unicast = (query.Class & 0x8000) != 0;
        var destination = unicast
            ? query.From
            : new IPEndPoint(MulticastGroup, MdnsPort);
        try
        {
            _socket.SendTo(packet, destination);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "mDNS: failed to send the answer");
        }
    }

    /// <summary>Sends the announcement: an mDNS response (with 0 questions)
    /// containing the 4 records PTR/SRV/TXT/A of the service.</summary>
    private void Announce(bool goodbye = false)
    {
        if (_socket == null || _advertisedIp == null) return;
        var packet = BuildResponse(null, goodbye, goodbye ? 0u : ServiceTtlSeconds, goodbye ? 0u : HostTtlSeconds);
        try
        {
            _socket.SendTo(packet, new IPEndPoint(MulticastGroup, MdnsPort));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: failed to send announcement");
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
    /// <param name="query">The query being answered (null for the announcement).</param>
    /// <param name="goodbye">The records with TTL 0 (the service is going away).</param>
    private byte[] BuildResponse(Query? query, bool goodbye, uint? serviceTtl = null, uint? hostTtl = null)
    {
        var q = query.GetValueOrDefault();
        var hasQuestion = query.HasValue;
        var serviceTtlValue = serviceTtl ?? ServiceTtlSeconds;
        var hostTtlValue = hostTtl ?? HostTtlSeconds;

        var serviceFqdn = ServiceType + ".local";
        var instanceFqdn = $"{_instance}.{ServiceType}.local";
        var hostFqdn = $"{_instance}.local";

        var ptr = BuildRecord(EncodeName(serviceFqdn), 12, 1, serviceTtlValue, EncodeName(instanceFqdn));
        var srvData = new List<byte>();
        srvData.AddRange(U16(0));            // priority
        srvData.AddRange(U16(0));            // weight
        srvData.AddRange(U16((ushort)_port));
        srvData.AddRange(EncodeName(hostFqdn));
        var srv = BuildRecord(EncodeName(instanceFqdn), 33, 1, serviceTtlValue, srvData.ToArray());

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
        var txt = BuildRecord(EncodeName(instanceFqdn), 16, 1, serviceTtlValue, txtData.ToArray());

        var aData = _advertisedIp!.GetAddressBytes().Take(4).ToArray();
        var a = BuildRecord(EncodeName(hostFqdn), 1, 1, hostTtlValue, aData);

        using var ms = new MemoryStream();
        // 12-byte DNS header: ID, FLAGS (QR|AA), QDCOUNT, ANCOUNT, NSCOUNT, ARCOUNT.
        ms.Write(U16(hasQuestion ? q.Id : 0));  // ID = the id of the query (0 for the announcement)
        // FLAGS: QR=1 (response, 0x8000) + AA=1 (authoritative, 0x0400).
        // Without the QR bit the packet is a query and the clients ignore it.
        ms.Write(U16(0x8400));
        ms.Write(U16(hasQuestion ? 1 : 0));  // QDCOUNT: the question is echoed
        ms.Write(U16(4));     // ANCOUNT
        ms.Write(U16(0));     // NSCOUNT
        ms.Write(U16(0));     // ARCOUNT
        if (hasQuestion)
        {
            // The question of the query, as it was received.
            ms.Write(EncodeName(q.Name));
            ms.Write(U16(q.Type));
            ms.Write(U16(q.Class));
        }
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

    /// <summary>The first question of an mDNS query.</summary>
    private readonly record struct Query(ushort Id, string Name, ushort Type, ushort Class, IPEndPoint From);

    /// <summary>Decodes the first question of the packet (the case that interests
    /// the announcer).</summary>
    private static Query? ParseQuery(byte[] buf, int len, IPEndPoint from)
    {
        if (len < 12) return null;
        var qdcount = (buf[4] << 8) | buf[5];
        if (qdcount == 0 || len < 12) return null;
        var id = (ushort)((buf[0] << 8) | buf[1]);
        var off = 12;
        var sb = new StringBuilder();
        while (off < len && buf[off] != 0)
        {
            var labelLen = buf[off++];
            if (off + labelLen > len) return null;
            sb.Append(Encoding.ASCII.GetString(buf, off, labelLen));
            sb.Append('.');
            off += labelLen;
        }
        if (off + 4 > len) return null;
        var type = (ushort)((buf[off] << 8) | buf[off + 1]);
        var cls = (ushort)((buf[off + 2] << 8) | buf[off + 3]);
        var name = sb.ToString().TrimEnd('.').ToLowerInvariant();
        if (name.Length == 0) return null;
        return new Query(id, name, type, cls, from);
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
