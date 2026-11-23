package dev.ailocalserver.android

import java.net.Inet4Address
import java.net.NetworkInterface

/**
 * The network interfaces of the phone, with a friendly label: Wi-Fi, hotspot, mobile data.
 * The HTTP server can bind to all of them (0.0.0.0) or to a single address.
 */
object NetworkInfo {

    data class Iface(
        val name: String,
        val ip: String,
        val up: Boolean,
        val loopback: Boolean,
        val kind: String,
    ) {
        val label: String get() = "$name · $ip"
    }

    fun interfaces(): List<Iface> {
        val result = ArrayList<Iface>()
        try {
            val nif = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            for (iface in nif) {
                if (!iface.isUp) continue
                for (address in iface.inetAddresses) {
                    if (address is Inet4Address && !address.isLinkLocalAddress) {
                        val ip = address.hostAddress ?: continue
                        result.add(
                            Iface(
                                name = iface.name,
                                ip = ip,
                                up = iface.isUp,
                                loopback = iface.isLoopback,
                                kind = kindOf(iface.name),
                            ),
                        )
                    }
                }
            }
        } catch (_: Throwable) { }
        return result
    }

    /** Friendly name from the interface name (wlan0 = Wi-Fi, ap0 = hotspot, rmnet = mobile). */
    private fun kindOf(name: String): String = when {
        name.startsWith("wlan") -> "Wi-Fi"
        name.startsWith("ap") || name.contains("hotspot") -> "Hotspot"
        name.startsWith("rmnet") -> "Mobile"
        name == "lo" -> "Localhost"
        else -> "Rete"
    }
}