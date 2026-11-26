package dev.ailocalvoiceserver.android

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.net.wifi.WifiManager
import android.telephony.TelephonyManager
import android.telephony.SubscriptionManager
import androidx.core.content.ContextCompat
import java.net.Inet4Address
import java.net.NetworkInterface

/**
 * The network interfaces of the phone with a **friendly** description: the Wi-Fi SSID,
 * the mobile operator, the hotspot. The HTTP server can bind to all of them (0.0.0.0)
 * or to a single address.
 */
object NetworkInfo {

    data class Iface(
        val name: String,
        val ip: String,
        val up: Boolean,
        val loopback: Boolean,
        val kind: String,
        val detail: String,
    ) {
        /** "Wi-Fi · CasaWiFi · 192.168.1.5" */
        val label: String get() = listOf(kind, detail, ip).filter { it.isNotBlank() }.joinToString(" · ")
    }

    fun interfaces(context: Context): List<Iface> {
        val wifiName = wifiSsid(context)
        val operator = mobileOperator(context)
        val result = ArrayList<Iface>()
        try {
            val nif = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            for (iface in nif) {
                if (!iface.isUp) continue
                for (address in iface.inetAddresses) {
                    if (address is Inet4Address && !address.isLinkLocalAddress) {
                        val ip = address.hostAddress ?: continue
                        val kind = kindOf(iface.name)
                        val detail = when (kind) {
                            "Wi-Fi" -> wifiName
                            "Hotspot" -> "Hotspot"
                            "Mobile" -> operator
                            else -> ""
                        }
                        result.add(Iface(iface.name, ip, iface.isUp, iface.isLoopback, kind, detail))
                    }
                }
            }
        } catch (_: Throwable) { }
        return result
    }

    /** The SSID of the Wi-Fi network the phone is connected to ("" if unknown). */
    private fun wifiSsid(context: Context): String {
        val permission = ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_FINE_LOCATION)
        if (permission != PackageManager.PERMISSION_GRANTED) return ""
        return try {
            val wifi = context.getSystemService(Context.WIFI_SERVICE) as? WifiManager ?: return ""
            val info = wifi.connectionInfo ?: return ""
            info.ssid?.removeSurrounding("\"")?.takeIf { it != "<unknown ssid>" } ?: ""
        } catch (_: Throwable) { "" }
    }

    /** The name of the mobile operator (SIM), "" if not available. */
    private fun mobileOperator(context: Context): String {
        return try {
            val tm = context.getSystemService(Context.TELEPHONY_SERVICE) as? TelephonyManager ?: return ""
            tm.simOperatorName?.takeIf { it.isNotBlank() }
                ?: tm.networkOperatorName?.takeIf { it.isNotBlank() }
                ?: ""
        } catch (_: Throwable) { "" }
    }

    /** The active SIMs: slot, carrier name (TIM, Ho., ...). */
    data class Sim(val slot: Int, val carrier: String)

    fun subscriptions(context: Context): List<Sim> {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.READ_PHONE_STATE)
            != PackageManager.PERMISSION_GRANTED
        ) return emptyList()
        return try {
            val sm = context.getSystemService(Context.TELEPHONY_SUBSCRIPTION_SERVICE) as? SubscriptionManager
                ?: return emptyList()
            val list = sm.activeSubscriptionInfoList ?: return emptyList()
            (0 until list.size).map { i ->
                val info = list[i]
                Sim(info.simSlotIndex, info.carrierName?.toString()?.trim().orEmpty())
            }
        } catch (_: Throwable) {
            emptyList()
        }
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