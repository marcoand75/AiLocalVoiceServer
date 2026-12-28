package dev.ailocalvoiceserver.android

import android.app.ActivityManager
import android.content.Context
import android.os.Debug
import kotlinx.serialization.Serializable
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong

@Serializable
data class ActiveOpSnapshot(
    val method: String,
    val path: String,
    val kind: String,
    val elapsedMs: Long,
    val startedAt: String,
)

@Serializable
data class LiveMemorySnapshot(
    val serverRamMb: Long,
    val enginesRamMb: Long,
    val totalAppRamMb: Long,
    val childProcessCount: Int,
    val systemTotalMb: Long,
    val systemUsedMb: Long,
    val systemFreeMb: Long,
)

@Serializable
data class LiveGpuSnapshot(
    val available: Boolean,
    val cpuOnlyMode: Boolean,
    val name: String,
    val utilizationPct: Int,
    val vramTotalMb: Long,
    val vramUsedMb: Long,
    val vramFreeMb: Long,
    val appVramMb: Long,
)

@Serializable
data class LiveEnginesSnapshot(
    val llm: Boolean,
    val stt: Boolean,
    val tts: Boolean,
    val isOmni: Boolean,
)

@Serializable
data class LiveStatusSnapshot(
    val timestamp: String,
    val state: String,
    val activeCount: Int,
    val active: List<ActiveOpSnapshot>,
    val memory: LiveMemorySnapshot,
    val gpu: LiveGpuSnapshot,
    val engines: LiveEnginesSnapshot,
)

@Serializable
data class ActivityEntry(
    val id: Long,
    val method: String,
    val path: String,
    val startedAt: String,
    val completedAt: String? = null,
    val statusCode: Int? = null,
    val error: String? = null,
)

/**
 * Lightweight realtime telemetry tracker for Android (matches desktop GET /api/status/live
 * and GET /api/activity).
 */
object LiveStatus {
    private data class ActiveOp(
        val id: Long,
        val method: String,
        val path: String,
        val kind: String,
        val startNs: Long,
        val startedAt: String,
    )

    private val seq = AtomicLong(0)
    private val active = ConcurrentHashMap<Long, ActiveOp>()
    private val recent = ArrayDeque<ActivityEntry>()
    private val recentLock = Any()

    fun begin(method: String, path: String): Long {
        val id = seq.incrementAndGet()
        val startedAt = Instant.now().toString()
        active[id] = ActiveOp(
            id = id,
            method = method,
            path = path,
            kind = classify(path),
            startNs = System.nanoTime(),
            startedAt = startedAt,
        )
        return id
    }

    fun end(id: Long, statusCode: Int = 200, error: String? = null) {
        val op = active.remove(id) ?: return
        val entry = ActivityEntry(
            id = op.id,
            method = op.method,
            path = op.path,
            startedAt = op.startedAt,
            completedAt = Instant.now().toString(),
            statusCode = statusCode,
            error = error,
        )
        synchronized(recentLock) {
            recent.addFirst(entry)
            while (recent.size > 100) recent.removeLast()
        }
    }

    fun recent(take: Int = 50): List<ActivityEntry> = synchronized(recentLock) {
        recent.take(take.coerceIn(1, 100))
    }

    fun snapshot(context: Context?): LiveStatusSnapshot {
        val nowNs = System.nanoTime()
        val ops = active.values
            .sortedBy { it.startNs }
            .map {
                ActiveOpSnapshot(
                    method = it.method,
                    path = it.path,
                    kind = it.kind,
                    elapsedMs = ((nowNs - it.startNs) / 1_000_000L).coerceAtLeast(0L),
                    startedAt = it.startedAt,
                )
            }

        var appMb = 0L
        var sysTotalMb = 0L
        var sysFreeMb = 0L
        if (context != null) {
            runCatching {
                val am = context.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
                val mi = ActivityManager.MemoryInfo()
                am.getMemoryInfo(mi)
                sysTotalMb = mi.totalMem / (1024L * 1024L)
                sysFreeMb = mi.availMem / (1024L * 1024L)
            }
        }
        runCatching {
            val memInfo = Debug.MemoryInfo()
            Debug.getMemoryInfo(memInfo)
            appMb = (memInfo.totalPss / 1024).toLong()
        }
        if (appMb <= 0L) {
            val rt = Runtime.getRuntime()
            appMb = ((rt.totalMemory() - rt.freeMemory()) / (1024L * 1024L)).coerceAtLeast(1L)
        }
        val sysUsedMb = (sysTotalMb - sysFreeMb).coerceAtLeast(0L)

        val gpuInfo = context?.let { runCatching { GpuInfo.detect(it) }.getOrNull() }
        val gpuActive = LlamaEngine.gpuLayers > 0
        val settings = ApiServer.settings
        val isOmni = settings.llm.provider == EngineSettings.PROVIDER_OMNI

        return LiveStatusSnapshot(
            timestamp = Instant.now().toString(),
            state = if (ops.isNotEmpty()) "busy" else "idle",
            activeCount = ops.size,
            active = ops,
            memory = LiveMemorySnapshot(
                serverRamMb = appMb,
                enginesRamMb = 0L,
                totalAppRamMb = appMb,
                childProcessCount = 0,
                systemTotalMb = sysTotalMb,
                systemUsedMb = sysUsedMb,
                systemFreeMb = sysFreeMb,
            ),
            gpu = LiveGpuSnapshot(
                available = gpuActive,
                cpuOnlyMode = !gpuActive,
                name = gpuInfo?.gpu?.ifBlank { LlamaEngine.backendLabel() } ?: LlamaEngine.backendLabel(),
                utilizationPct = 0,
                vramTotalMb = 0L,
                vramUsedMb = 0L,
                vramFreeMb = 0L,
                appVramMb = 0L,
            ),
            engines = LiveEnginesSnapshot(
                llm = LlamaEngine.loaded,
                stt = LlamaEngine.loaded,
                tts = LlamaEngine.loaded,
                isOmni = isOmni,
            ),
        )
    }

    private fun classify(path: String): String = when {
        path.startsWith("/v1/chat") -> "chat"
        path.startsWith("/v1/audio/speech") || path.startsWith("/generate") -> "tts"
        path.startsWith("/v1/audio/transcriptions") || path.startsWith("/v1/audio/translations") || path.startsWith("/transcribe") -> "stt"
        path.startsWith("/v1/voice/chat") -> "voice"
        path.startsWith("/api/tts/qwen/voices") -> "service"
        else -> "api"
    }
}
