package dev.ailocalvoiceserver.android

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.util.Log
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import javax.jmdns.JmDNS
import javax.jmdns.ServiceInfo

/**
 * Announces this server on the local network with mDNS/DNS-SD (the same
 * protocol and service type as the desktop server) so that clients (for
 * example an ESP32) can discover the IP, the port and the device name in
 * operation without any fixed configuration.
 *
 * The instance name is the device name and the TXT record carries the LAN IP,
 * the port, the platform and the API base URL. A failure of the announcement
 * only logs: the HTTP server keeps working.
 */
object ServiceDiscoveryAnnouncer {
    private const val TAG = "AilvsMdns"

    /**
     * The DNS-SD service type. The label of a service type can be at most 15 bytes
     * (RFC 6763): "ailocalvoice" is 13, "ailocalvoiceserver" is 18 and every real
     * publisher (NsdManager, JmDNS, zeroconf) refuses a longer one.
     */
    const val SERVICE_TYPE = "_ailocalvoice._tcp.local."

    private var jmDns: JmDNS? = null
    private var info: ServiceInfo? = null
    private var lock: WifiManager.MulticastLock? = null
    private var running = false

    /** Starts (or restarts) the announcement. Never throws. */
    @Synchronized
    fun start(context: Context, port: Int, deviceName: String) {
        stop()
        try {
            val rawName = System.getenv("AILOCAL_MDNS_NAME")?.takeIf { it.isNotBlank() }
                ?: deviceName.ifBlank { Build.MODEL ?: "android" }
            val instance = sanitize(rawName)
            val ip = lanIpv4()

            val ml = (context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager)
                ?.createMulticastLock("ailvs-mdns")
                ?.apply { setReferenceCounted(false) }
            ml?.acquire()
            lock = ml

            val jm = if (ip != null) JmDNS.create(InetAddress.getByName(ip)) else JmDNS.create()
            jmDns = jm

            val version = runCatching {
                context.packageManager.getPackageInfo(context.packageName, 0).versionName
            }.getOrNull() ?: "1.1.0"

            val props = mapOf(
                "name" to rawName,
                "port" to port.toString(),
                "ip" to (ip ?: ""),
                "version" to version,
                "platform" to "android",
                "api" to "http://${ip ?: ""}:$port",
                "endpoints" to "chat,stt,tts",
            )
            val si = ServiceInfo.create(SERVICE_TYPE, instance, port, 0, 0, props)
            jm.registerService(si)
            info = si
            running = true
            Log.i(TAG, "announcing $instance$SERVICE_TYPE on ${ip ?: "?"}:$port")
        } catch (t: Throwable) {
            Log.w(TAG, "mDNS announce failed: ${t.message}")
            stop()
        }
    }

    @Synchronized
    fun stop() {
        runCatching { if (running) info?.let { jmDns?.unregisterService(it) } }
        runCatching { jmDns?.close() }
        runCatching { lock?.release() }
        jmDns = null
        info = null
        lock = null
        running = false
    }

    /** The first non-loopback IPv4 address of an up interface, or null. */
    fun lanIpv4(): String? {
        try {
            for (nif in NetworkInterface.getNetworkInterfaces()) {
                if (!nif.isUp || nif.isLoopback) continue
                for (addr in nif.inetAddresses) {
                    if (addr is Inet4Address && !addr.isLoopbackAddress) {
                        return addr.hostAddress
                    }
                }
            }
        } catch (_: Exception) {
            // no usable interface
        }
        return null
    }

    /** Instance name: lowercase, no characters that would make the FQDN
     *  ambiguous (dot, space, underscore, slashes become dashes), max 60 chars. */
    internal fun sanitize(raw: String): String {
        val cleaned = raw.trim().lowercase()
            .replace(" ", "-").replace(".", "-").replace("_", "-")
            .replace("/", "-").replace("\\", "-")
        val kept = buildString {
            for (c in cleaned) {
                if (c.isLetterOrDigit() || c == '-') append(c)
                if (length >= 60) break
            }
        }
        val name = kept.trim('-')
        return name.ifEmpty { "ailocalvoiceserver" }
    }
}
