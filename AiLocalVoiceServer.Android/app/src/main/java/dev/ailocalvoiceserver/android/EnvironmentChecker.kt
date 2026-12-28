package dev.ailocalvoiceserver.android

import android.Manifest
import android.app.ActivityManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Environment
import android.os.StatFs
import androidx.core.content.ContextCompat
import kotlinx.serialization.Serializable
import java.io.File

@Serializable
data class EnvCheckItem(
    val id: String,
    val label: String,
    val status: String, // ok | warn | error
    val value: String,
    val detail: String = "",
)

@Serializable
data class EnvCheckReport(
    val okCount: Int,
    val warnCount: Int,
    val errorCount: Int,
    val checks: List<EnvCheckItem>,
)

/** Mobile diagnostics report exposed on GET /api/environment/check and shown in Settings. */
object EnvironmentChecker {
    fun run(context: Context): EnvCheckReport {
        val items = mutableListOf<EnvCheckItem>()

        // 1. Storage access
        val storageOk = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            Environment.isExternalStorageManager()
        } else {
            ContextCompat.checkSelfPermission(context, Manifest.permission.READ_EXTERNAL_STORAGE) ==
                PackageManager.PERMISSION_GRANTED
        }
        items += EnvCheckItem(
            id = "storage",
            label = "Accesso file",
            status = if (storageOk) "ok" else "warn",
            value = if (storageOk) "concesso" else "solo archivio app",
            detail = if (storageOk) "Lettura diretta di Download/LFM3 abilitata." else "Concedi l'accesso per leggere modelli in Download/LFM3.",
        )

        // 2. Microphone permission
        val micOk = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
            PackageManager.PERMISSION_GRANTED
        items += EnvCheckItem(
            id = "mic",
            label = "Microfono",
            status = if (micOk) "ok" else "warn",
            value = if (micOk) "concesso" else "mancante",
            detail = "Necessario per chat vocale e registrazione voci clonate.",
        )

        // 3. Omni model on disk
        val settings = ApiServer.settings
        val modelExists = settings.modelPath.isNotBlank() && File(settings.modelPath).isFile
        val mmprojExists = settings.mmprojPath.isNotBlank() && File(settings.mmprojPath).isFile
        items += EnvCheckItem(
            id = "omni_model",
            label = "Modello LFM3-Omni",
            status = if (modelExists && mmprojExists) "ok" else if (modelExists) "warn" else "error",
            value = if (modelExists) File(settings.modelPath).name else "non trovato",
            detail = if (mmprojExists) "mmproj presente: ${File(settings.mmprojPath).name}" else "mmproj mancante (richiesto per audio).",
        )

        // 4. Qwen3-TTS Base INT4 presence + voices
        val qwenBase = QwenVoiceStore.findBaseInt4Dir(context)
        val qwenVoices = QwenVoiceStore.list(context)
        items += EnvCheckItem(
            id = "qwen_int4",
            label = "Qwen3-TTS Base INT4",
            status = if (qwenBase != null) "ok" else "warn",
            value = if (qwenBase != null) "presente (${qwenVoices.size} voci)" else "${qwenVoices.size} voci locali (modello assente)",
            detail = if (qwenBase != null) {
                if (QwenTtsEngine.loaded) {
                    "Attivo on-device (ONNX CPU, KV-cache nativo zero-copy, 9 preset + ${qwenVoices.size} voci clonate)."
                } else {
                    "Pronto su disco (caricamento lazy alla prima sintesi, 9 preset + ${qwenVoices.size} voci clonate)."
                }
            } else {
                "Copia QwenTTS-Base-int4 in Download/LFM3/ per attivare la sintesi on-device (9 preset + voci clonate)."
            },
        )

        // 5. Free storage
        runCatching {
            val stat = StatFs(context.filesDir.absolutePath)
            val freeGb = stat.availableBytes / (1024.0 * 1024.0 * 1024.0)
            items += EnvCheckItem(
                id = "disk",
                label = "Spazio libero",
                status = when {
                    freeGb >= 6.0 -> "ok"
                    freeGb >= 2.0 -> "warn"
                    else -> "error"
                },
                value = "%.1f GB".format(freeGb),
                detail = "Consigliati ≥ 6 GB per LFM3-Omni + Qwen3-TTS Base INT4.",
            )
        }

        // 6. System RAM
        runCatching {
            val am = context.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
            val mi = ActivityManager.MemoryInfo()
            am.getMemoryInfo(mi)
            val totalGb = mi.totalMem / (1024.0 * 1024.0 * 1024.0)
            val freeGb = mi.availMem / (1024.0 * 1024.0 * 1024.0)
            items += EnvCheckItem(
                id = "ram",
                label = "RAM dispositivo",
                status = if (freeGb >= 2.5) "ok" else if (freeGb >= 1.2) "warn" else "error",
                value = "%.1f / %.1f GB liberi".format(freeGb, totalGb),
                detail = "Un 2B Q4 + KV cache usa ~2–3 GB; Qwen3-TTS INT4 aggiunge ~2–3 GB.",
            )
        }

        // 7. GPU / Backend
        val gpu = GpuInfo.detect(context)
        items += EnvCheckItem(
            id = "gpu",
            label = "Accelerazione",
            status = "ok",
            value = LlamaEngine.backendLabel(),
            detail = "${gpu.gpu} · Vulkan ${gpu.vulkanLabel} · ${gpu.cpuCores} core",
        )

        return EnvCheckReport(
            okCount = items.count { it.status == "ok" },
            warnCount = items.count { it.status == "warn" },
            errorCount = items.count { it.status == "error" },
            checks = items,
        )
    }
}
