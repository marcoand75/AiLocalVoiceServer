package dev.ailocalvoiceserver.android

import android.app.ActivityManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import java.io.File

/**
 * What the device has: SoC, GPU (from sysfs or the SoC model), GLES version, Vulkan
 * support, CPU cores and the memory available to the app.
 *
 * The GPU name is read from sysfs (Adreno exposes it) or derived from Build.SOC_MODEL:
 * no EGL context is needed, so the detection is safe on any device.
 */
object GpuInfo {

    data class Info(
        val soc: String,
        val gpu: String,
        val gles: String,
        val vulkan: Boolean,
        val vulkanVersion: Int,
        val cpuCores: Int,
        val ramMb: Long,
    ) {
        /** ggml-vulkan requires Vulkan 1.2 (0x00402000). */
        val vulkanSupported: Boolean get() = vulkan && vulkanVersion >= 0x00402000

        val vulkanVersionText: String
            get() = if (!vulkan || vulkanVersion <= 0) "no"
            else "${vulkanVersion ushr 22}.${(vulkanVersion ushr 12) and 0x3FF}"

        val vulkanLabel: String
            get() = when {
                !vulkan -> "no"
                vulkanSupported -> vulkanVersionText
                else -> "$vulkanVersionText (< 1.2)"
            }
    }

    fun detect(context: Context): Info {
        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        val gles = am?.deviceConfigurationInfo?.glEsVersion ?: "?"
        val vulkanFeature = context.packageManager.systemAvailableFeatures
            ?.firstOrNull { it.name == PackageManager.FEATURE_VULKAN_HARDWARE_VERSION }
        val vulkan = vulkanFeature != null || context.packageManager
            .hasSystemFeature(PackageManager.FEATURE_VULKAN_HARDWARE_VERSION)
        val vulkanVersion = vulkanFeature?.version ?: 0
        val soc = if (Build.VERSION.SDK_INT >= 31) {
            listOf(Build.SOC_MANUFACTURER, Build.SOC_MODEL).filter { it.isNotBlank() }.joinToString(" ")
                .ifBlank { Build.HARDWARE }
        } else {
            Build.HARDWARE
        }
        return Info(
            soc = soc,
            gpu = gpuName() ?: soc,
            gles = gles,
            vulkan = vulkan,
            vulkanVersion = vulkanVersion,
            cpuCores = Runtime.getRuntime().availableProcessors(),
            ramMb = (am?.memoryClass?.toLong() ?: 0L) * 1024,
        ).also {
            android.util.Log.i(
                "GpuInfo",
                "soc=${it.soc} gpu=${it.gpu} gles=${it.gles} vulkan=${it.vulkanLabel} " +
                    "cpu=${it.cpuCores} ram=${it.ramMb}MB",
            )
        }
    }

    /** Adreno exposes the GPU model in sysfs; readable without root on most devices. */
    private fun gpuName(): String? {
        for (path in listOf(
            "/sys/class/kgsl/kgsl-3d0/gpu_model",
            "/sys/class/kgsl/kgsl-3d0/gpuclk",
        )) {
            try {
                val file = File(path)
                if (file.canRead()) {
                    val value = file.readText().trim()
                    if (value.isNotEmpty() && !value.equals("0", ignoreCase = true)) return value
                }
            } catch (_: Throwable) { }
        }
        return null
    }
}