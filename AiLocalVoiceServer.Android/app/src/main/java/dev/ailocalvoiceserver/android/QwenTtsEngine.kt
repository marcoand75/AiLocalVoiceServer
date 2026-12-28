package dev.ailocalvoiceserver.android

import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.FloatBuffer
import java.nio.LongBuffer
import kotlin.math.exp
import kotlin.random.Random

/**
 * Real on-device Qwen3-TTS Base INT4 engine running natively on Android via ONNX Runtime
 * (`com.microsoft.onnxruntime:onnxruntime-android`).
 *
 * Key optimizations for mobile (fixes Java heap OOM & eliminates GC slowdown):
 * - Memory-maps `text_embedding.npy` (1.24 GB) via `FileChannel.MapMode.READ_ONLY` (~0 MB heap).
 * - Uses **zero-copy native KV-cache**: `present_keys`/`present_values` from `talker_decode.onnx`
 *   and `code_predictor.onnx` stay in native C++ memory between steps — never copied into JVM
 *   `FloatArray`s (eliminating ~85 MB/frame of heap churn and preventing OOM on long utterances).
 * - Copies `talker_prefill.onnx` per-layer KV outputs into a single **off-heap direct ByteBuffer**
 *   that is immediately freed after decode step 0.
 * - Supports both **all 9 preset voices** (`ryan`, `serena`, `vivian`, `aiden`, `eric`, `dylan`,
 *   `uncle_fu`, `ono_anna`, `sohee`) via extracted CustomVoice speaker embeddings AND **cloned
 *   voices** (`clone:<id>`) with full ICL (`embedding.f32` + `codes.bin` + `refText`).
 */
object QwenTtsEngine {
    @Volatile
    var loaded: Boolean = false
        private set

    @Volatile
    var modelDir: String = ""
        private set

    @Volatile
    var lastError: String? = null
        private set

    private var env: OrtEnvironment? = null
    private var embeddings: QwenEmbeddings? = null
    private var tokenizer: QwenTokenizer? = null
    private var prefillSession: OrtSession? = null
    private var decodeSession: OrtSession? = null
    private var cpSession: OrtSession? = null
    private var vocoderSession: OrtSession? = null
    private val lock = Any()

    fun load(dir: File, threads: Int = 4): Boolean = synchronized(lock) {
        if (loaded && modelDir == dir.absolutePath) return true
        freeInternal()
        return try {
            val useThreads = threads.coerceIn(1, Runtime.getRuntime().availableProcessors())
            LogFile.append("qwen", "caricamento QwenTTS-Base-int4 da ${dir.absolutePath} (threads=$useThreads)")
            val ortEnv = OrtEnvironment.getEnvironment()
            val opts = OrtSession.SessionOptions().apply {
                setOptimizationLevel(OrtSession.SessionOptions.OptLevel.ALL_OPT)
                setIntraOpNumThreads(useThreads)
                setInterOpNumThreads(1)
                setExecutionMode(OrtSession.SessionOptions.ExecutionMode.SEQUENTIAL)
                setCPUArenaAllocator(true)
            }
            embeddings = QwenEmbeddings(File(dir, "embeddings"))
            tokenizer = QwenTokenizer(File(dir, "tokenizer"))
            prefillSession = ortEnv.createSession(File(dir, "talker_prefill.onnx").absolutePath, opts)
            decodeSession = ortEnv.createSession(File(dir, "talker_decode.onnx").absolutePath, opts)
            cpSession = ortEnv.createSession(File(dir, "code_predictor.onnx").absolutePath, opts)
            vocoderSession = ortEnv.createSession(File(dir, "vocoder.onnx").absolutePath, opts)
            env = ortEnv
            modelDir = dir.absolutePath
            loaded = true
            lastError = null
            LogFile.append("qwen", "Qwen3-TTS Base INT4 pronto (CPU ONNX, native zero-copy KV-cache, threads=$useThreads)")
            true
        } catch (t: Throwable) {
            lastError = t.message ?: t.javaClass.simpleName
            LogFile.append("qwen", "errore caricamento: $lastError")
            freeInternal()
            false
        }
    }

    fun free() = synchronized(lock) {
        freeInternal()
    }

    private fun freeInternal() {
        runCatching { prefillSession?.close() }
        runCatching { decodeSession?.close() }
        runCatching { cpSession?.close() }
        runCatching { vocoderSession?.close() }
        runCatching { embeddings?.close() }
        prefillSession = null
        decodeSession = null
        cpSession = null
        vocoderSession = null
        embeddings = null
        tokenizer = null
        loaded = false
        modelDir = ""
    }

    /**
     * Synthesizes 24 kHz mono 16-bit PCM WAV using either:
     * - a cloned voice (`embedding.f32` + optional `codes.bin` + `refText` for full ICL), or
     * - a preset voice (`assets/qwen_presets/<name>.f32`, x-vector-only mode, `hasIcl = false`).
     */
    fun synthesize(
        text: String,
        speakerEmbedding: FloatArray,
        refText: String?,
        refAudioCodes: LongArray?, // flattened [1, T, 16]
        refAudioFrames: Int,
        language: String?,
        speakerDialect: String? = null,
        maxNewTokens: Int = 512,
        temperature: Float = 0.9f,
        topK: Int = 50,
        repPenalty: Float = 1.05f,
    ): ByteArray = synchronized(lock) {
        check(loaded) { "Qwen3-TTS Base INT4 non è caricato." }
        val ort = env!!
        val emb = embeddings!!
        val tok = tokenizer!!
        val cfg = emb.config
        val t0 = System.currentTimeMillis()

        val rawLang = mapLanguage(language)
        val langName = if (!speakerDialect.isNullOrBlank() && (rawLang == "chinese" || rawLang == "auto")) {
            speakerDialect.lowercase()
        } else rawLang

        val tokenIds = tok.buildCustomVoicePrompt(text.trim())
        val hasIcl = !refText.isNullOrBlank() && refAudioCodes != null && refAudioFrames > 0
        val refTokenIds = if (hasIcl) tok.encode(refText!!.trim()) else null

        LogFile.append(
            "qwen",
            "sintesi: ${tokenIds.size} tok, lang=$langName, icl=$hasIcl (frames=$refAudioFrames)",
        )

        val (prefillEmbeds, prefillLen, trailingText) = buildPrefillEmbedding(
            emb, cfg, tokenIds, speakerEmbedding, langName, refTokenIds, refAudioCodes, refAudioFrames
        )

        val h = cfg.hiddenSize
        val v = cfg.talkerVocabSize
        val logitsBuf = FloatArray(v)
        val hiddenLast = FloatArray(h)

        // Direct off-heap buffers for prefill -> decode step 0 KV handoff (0 bytes Java heap!).
        val layerSize = cfg.talkerKvHeads * prefillLen * cfg.talkerHeadDim
        val kvTotalBytes = cfg.talkerLayers * layerSize * 4
        var initKeysDirect: ByteBuffer? = ByteBuffer.allocateDirect(kvTotalBytes).order(ByteOrder.nativeOrder())
        var initValuesDirect: ByteBuffer? = ByteBuffer.allocateDirect(kvTotalBytes).order(ByteOrder.nativeOrder())
        var initKeysTensor: OnnxTensor? = null
        var initValuesTensor: OnnxTensor? = null
        var prevDecResult: OrtSession.Result? = null
        var emptyCpKeysT: OnnxTensor? = null
        var emptyCpValuesT: OnnxTensor? = null

        val generatedTokens = ArrayList<Int>(128)
        val generatedCodes = ArrayList<LongArray>(128)

        try {
            // 1. Prefill
            val maskBuf = LongArray(prefillLen) { 1L }
            val posBuf = LongArray(3 * prefillLen) { idx -> (idx % prefillLen).toLong() }

            OnnxTensor.createTensor(ort, FloatBuffer.wrap(prefillEmbeds), longArrayOf(1, prefillLen.toLong(), h.toLong())).use { eT ->
                OnnxTensor.createTensor(ort, LongBuffer.wrap(maskBuf), longArrayOf(1, prefillLen.toLong())).use { mT ->
                    OnnxTensor.createTensor(ort, LongBuffer.wrap(posBuf), longArrayOf(3, 1, prefillLen.toLong())).use { pT ->
                        prefillSession!!.run(mapOf("inputs_embeds" to eT, "attention_mask" to mT, "position_ids" to pT)).use { outs ->
                            copyLastFloats(outs.get(0) as OnnxTensor, logitsBuf)
                            copyLastFloats(outs.get(1) as OnnxTensor, hiddenLast)
                            val kDst = initKeysDirect!!.asFloatBuffer()
                            val vDst = initValuesDirect!!.asFloatBuffer()
                            for (layer in 0 until cfg.talkerLayers) {
                                val kSrc = (outs.get(2 + layer * 2) as OnnxTensor).floatBuffer
                                val vSrc = (outs.get(2 + layer * 2 + 1) as OnnxTensor).floatBuffer
                                kDst.put(kSrc.duplicate())
                                vDst.put(vSrc.duplicate())
                            }
                        }
                    }
                }
            }

            val tPrefill = System.currentTimeMillis() - t0
            LogFile.append("qwen", "prefill completato in ${tPrefill}ms (len=$prefillLen)")

            val initKvShape = longArrayOf(
                cfg.talkerLayers.toLong(), 1, cfg.talkerKvHeads.toLong(), prefillLen.toLong(), cfg.talkerHeadDim.toLong()
            )
            initKeysDirect!!.rewind()
            initValuesDirect!!.rewind()
            initKeysTensor = OnnxTensor.createTensor(ort, initKeysDirect!!.asFloatBuffer(), initKvShape)
            initValuesTensor = OnnxTensor.createTensor(ort, initValuesDirect!!.asFloatBuffer(), initKvShape)
            var curPastKeysT: OnnxTensor = initKeysTensor!!
            var curPastValuesT: OnnxTensor = initValuesTensor!!

            val tmp2048 = FloatArray(cfg.textHiddenSize)
            val ttsPadProj = FloatArray(h)
            emb.textEmbedding(cfg.ttsPadId, tmp2048)
            emb.textProjection(tmp2048, ttsPadProj)

            // Reusable scratch buffers
            val group0Embed = FloatArray(h)
            val cpEmbed = FloatArray(cfg.cpHiddenSize)
            val nextInput = FloatArray(h)
            val cpInputs2 = FloatArray(2 * h)
            val cpInputs1 = FloatArray(h)
            val cpLogitsBuf = FloatArray(cfg.cpVocabSize)
            val decPosArr = LongArray(3)
            val gsArr = LongArray(1)
            val decMaskMax = LongArray(prefillLen + maxNewTokens) { 1L }

            val cpShapeEmpty = longArrayOf(cfg.cpLayers.toLong(), 1, cfg.cpKvHeads.toLong(), 0, cfg.cpHeadDim.toLong())
            emptyCpKeysT = OnnxTensor.createTensor(ort, FloatBuffer.allocate(0), cpShapeEmpty)
            emptyCpValuesT = OnnxTensor.createTensor(ort, FloatBuffer.allocate(0), cpShapeEmpty)

            val tDecStart = System.currentTimeMillis()

            // 2. Autoregressive Talker decode loop with ZERO-COPY native KV-cache
            for (step in 0 until maxNewTokens) {
                if (step < 2) {
                    logitsBuf[cfg.codecEosId] = Float.NEGATIVE_INFINITY
                }
                val group0 = sampleToken(logitsBuf, cfg, temperature, topK, repPenalty, generatedTokens)
                if (group0 == cfg.codecEosId) break
                generatedTokens.add(group0)

                val codes = LongArray(16)
                codes[0] = group0.toLong()
                emb.talkerCodecEmbedding(group0, group0Embed)

                System.arraycopy(hiddenLast, 0, cpInputs2, 0, h)
                System.arraycopy(group0Embed, 0, cpInputs2, h, h)

                var prevCpResult: OrtSession.Result? = null
                var curCpPastK: OnnxTensor = emptyCpKeysT!!
                var curCpPastV: OnnxTensor = emptyCpValuesT!!

                try {
                    for (g in 1 until 16) {
                        val isFirst = (g == 1)
                        val seqLen = if (isFirst) 2L else 1L
                        val cpArr = if (isFirst) cpInputs2 else cpInputs1
                        gsArr[0] = (g - 1).toLong()

                        val nextCpResult: OrtSession.Result
                        OnnxTensor.createTensor(ort, FloatBuffer.wrap(cpArr), longArrayOf(1, seqLen, h.toLong())).use { ciT ->
                            OnnxTensor.createTensor(ort, LongBuffer.wrap(gsArr), longArrayOf(1)).use { gsT ->
                                nextCpResult = cpSession!!.run(
                                    mapOf(
                                        "inputs_embeds" to ciT,
                                        "generation_steps" to gsT,
                                        "past_keys" to curCpPastK,
                                        "past_values" to curCpPastV,
                                    )
                                )
                            }
                        }
                        // Previous native KV-cache is no longer needed once nextCpResult is computed.
                        prevCpResult?.close()
                        prevCpResult = nextCpResult

                        copyLastFloats(nextCpResult.get("logits").get() as OnnxTensor, cpLogitsBuf)
                        val cpTok = sampleTokenSimple(cpLogitsBuf, cfg.cpVocabSize, temperature, topK)
                        codes[g] = cpTok.toLong()
                        curCpPastK = nextCpResult.get("present_keys").get() as OnnxTensor
                        curCpPastV = nextCpResult.get("present_values").get() as OnnxTensor
                        if (g < 15) {
                            emb.cpCodecEmbedding(g - 1, cpTok, cpEmbed)
                            System.arraycopy(cpEmbed, 0, cpInputs1, 0, cfg.cpHiddenSize)
                        }
                    }
                } finally {
                    prevCpResult?.close()
                }

                generatedCodes.add(codes)
                if ((step + 1) % 10 == 0) {
                    val elapsed = (System.currentTimeMillis() - tDecStart) / 1000.0
                    LogFile.append(
                        "qwen",
                        "generati ${step + 1} frame (%.1fs, %.0f ms/f)".format(elapsed, (elapsed * 1000.0) / (step + 1)),
                    )
                }

                // Next talker input: sum all 16 embeddings + trailing text (or tts_pad)
                emb.talkerCodecEmbedding(codes[0].toInt(), nextInput)
                for (g in 1 until 16) {
                    emb.cpCodecEmbedding(g - 1, codes[g].toInt(), cpEmbed)
                    for (i in 0 until cfg.cpHiddenSize) nextInput[i] += cpEmbed[i]
                }
                val trail = if (step < trailingText.size) trailingText[step] else ttsPadProj
                for (i in 0 until h) nextInput[i] += trail[i]

                val totalLen = prefillLen + step + 1
                decPosArr[0] = (totalLen - 1).toLong()
                decPosArr[1] = (totalLen - 1).toLong()
                decPosArr[2] = (totalLen - 1).toLong()

                val nextDecResult: OrtSession.Result
                OnnxTensor.createTensor(ort, FloatBuffer.wrap(nextInput), longArrayOf(1, 1, h.toLong())).use { diT ->
                    OnnxTensor.createTensor(ort, LongBuffer.wrap(decMaskMax, 0, totalLen), longArrayOf(1, totalLen.toLong())).use { dmT ->
                        OnnxTensor.createTensor(ort, LongBuffer.wrap(decPosArr), longArrayOf(3, 1, 1)).use { dpT ->
                            nextDecResult = decodeSession!!.run(
                                mapOf(
                                    "inputs_embeds" to diT,
                                    "attention_mask" to dmT,
                                    "position_ids" to dpT,
                                    "past_keys" to curPastKeysT,
                                    "past_values" to curPastValuesT,
                                )
                            )
                        }
                    }
                }

                // Free previous native KV-cache immediately after the new step finishes!
                if (prevDecResult != null) {
                    prevDecResult!!.close()
                } else {
                    initKeysTensor?.close(); initKeysTensor = null
                    initValuesTensor?.close(); initValuesTensor = null
                    initKeysDirect = null
                    initValuesDirect = null
                }
                prevDecResult = nextDecResult

                copyLastFloats(nextDecResult.get("logits").get() as OnnxTensor, logitsBuf)
                copyLastFloats(nextDecResult.get("hidden_states").get() as OnnxTensor, hiddenLast)
                curPastKeysT = nextDecResult.get("present_keys").get() as OnnxTensor
                curPastValuesT = nextDecResult.get("present_values").get() as OnnxTensor
            }
        } finally {
            prevDecResult?.close()
            initKeysTensor?.close()
            initValuesTensor?.close()
            emptyCpKeysT?.close()
            emptyCpValuesT?.close()
        }

        val tFrames = generatedCodes.size
        check(tFrames > 0) { "Qwen3-TTS non ha generato frame audio." }
        val tVocStart = System.currentTimeMillis()
        LogFile.append("qwen", "decodifica vocoder: $tFrames frame...")

        // Convert to [1, 16, T] for vocoder.onnx
        val vocCodes = LongArray(16 * tFrames)
        for (g in 0 until 16) {
            for (t in 0 until tFrames) {
                vocCodes[g * tFrames + t] = generatedCodes[t][g]
            }
        }

        val waveform: FloatArray
        OnnxTensor.createTensor(ort, LongBuffer.wrap(vocCodes), longArrayOf(1, 16, tFrames.toLong())).use { cT ->
            vocoderSession!!.run(mapOf("codes" to cT)).use { outs ->
                val fb = (outs.get(0) as OnnxTensor).floatBuffer
                waveform = FloatArray(fb.remaining())
                fb.duplicate().get(waveform)
            }
        }

        val pcm = ByteArray(waveform.size * 2)
        for (i in waveform.indices) {
            val s = (waveform[i].coerceIn(-1f, 1f) * 32767f).toInt().toShort()
            pcm[i * 2] = (s.toInt() and 0xFF).toByte()
            pcm[i * 2 + 1] = ((s.toInt() shr 8) and 0xFF).toByte()
        }
        val wav = Wav.wrap(pcm, 24000, 1, 16)
        val durSec = waveform.size / 24000.0
        val vocMs = System.currentTimeMillis() - tVocStart
        val totalSec = (System.currentTimeMillis() - t0) / 1000.0
        LogFile.append("qwen", "fatto! %.2fs audio in %.1fs (vocoder %dms, %d byte)".format(durSec, totalSec, vocMs, wav.size))
        return wav
    }

    private data class PrefillBundle(
        val flatEmbeds: FloatArray,
        val seqLen: Int,
        val trailing: List<FloatArray>,
    )

    private fun buildPrefillEmbedding(
        emb: QwenEmbeddings,
        cfg: QwenModelConfig,
        tokenIds: IntArray,
        speakerEmbedding: FloatArray,
        language: String,
        refTokenIds: IntArray?,
        refAudioCodes: LongArray?,
        refAudioFrames: Int,
    ): PrefillBundle {
        val h = cfg.hiddenSize
        val textBuf = FloatArray(cfg.textHiddenSize)
        val projBuf = FloatArray(h)
        val codecBuf = FloatArray(h)

        val roleEmbeds = ArrayList<FloatArray>(3)
        for (i in 0 until 3) {
            emb.textEmbedding(tokenIds[i], textBuf)
            emb.textProjection(textBuf, projBuf)
            roleEmbeds.add(projBuf.copyOf())
        }

        val codecPrefix = ArrayList<Int>(8)
        if (!language.equals("auto", ignoreCase = true)) {
            val langId = cfg.languageIds[language.lowercase()] ?: cfg.languageIds["italian"] ?: 2070
            codecPrefix.add(cfg.codecThinkId)
            codecPrefix.add(cfg.codecThinkBosId)
            codecPrefix.add(langId)
            codecPrefix.add(cfg.codecThinkEosId)
        } else {
            codecPrefix.add(cfg.codecNoThinkId)
            codecPrefix.add(cfg.codecThinkBosId)
            codecPrefix.add(cfg.codecThinkEosId)
        }
        val speakerPos = codecPrefix.size
        codecPrefix.add(cfg.codecPadId) // overridden with speakerEmbedding
        codecPrefix.add(cfg.codecPadId)
        codecPrefix.add(cfg.codecBosId)

        val ttsPadProj = FloatArray(h)
        val ttsBosProj = FloatArray(h)
        val ttsEosProj = FloatArray(h)
        emb.textEmbedding(cfg.ttsPadId, textBuf); emb.textProjection(textBuf, ttsPadProj)
        emb.textEmbedding(cfg.ttsBosId, textBuf); emb.textProjection(textBuf, ttsBosProj)
        emb.textEmbedding(cfg.ttsEosId, textBuf); emb.textProjection(textBuf, ttsEosProj)

        val talkerInputs = ArrayList<FloatArray>(codecPrefix.size + refAudioFrames + tokenIds.size)
        for (i in 0 until codecPrefix.size - 2) {
            val combined = FloatArray(h)
            if (i == speakerPos) {
                for (j in 0 until h) combined[j] = ttsPadProj[j] + (if (j < speakerEmbedding.size) speakerEmbedding[j] else 0f)
            } else {
                emb.talkerCodecEmbedding(codecPrefix[i], codecBuf)
                for (j in 0 until h) combined[j] = ttsPadProj[j] + codecBuf[j]
            }
            talkerInputs.add(combined)
        }
        run {
            emb.talkerCodecEmbedding(codecPrefix[codecPrefix.size - 2], codecBuf)
            val combined = FloatArray(h)
            for (j in 0 until h) combined[j] = ttsBosProj[j] + codecBuf[j]
            talkerInputs.add(combined)
        }

        val hasIcl = refTokenIds != null && refAudioCodes != null && refAudioFrames > 0
        if (hasIcl) {
            val codecPadEmb = FloatArray(h)
            emb.talkerCodecEmbedding(cfg.codecPadId, codecPadEmb)

            for (tok in refTokenIds!!) {
                emb.textEmbedding(tok, textBuf)
                emb.textProjection(textBuf, projBuf)
                val combined = FloatArray(h)
                for (j in 0 until h) combined[j] = projBuf[j] + codecPadEmb[j]
                talkerInputs.add(combined)
            }
            for (i in 3 until tokenIds.size - 5) {
                emb.textEmbedding(tokenIds[i], textBuf)
                emb.textProjection(textBuf, projBuf)
                val combined = FloatArray(h)
                for (j in 0 until h) combined[j] = projBuf[j] + codecPadEmb[j]
                talkerInputs.add(combined)
            }
            run {
                val combined = FloatArray(h)
                for (j in 0 until h) combined[j] = ttsEosProj[j] + codecPadEmb[j]
                talkerInputs.add(combined)
            }
            run {
                val bosEmb = FloatArray(h)
                emb.talkerCodecEmbedding(cfg.codecBosId, bosEmb)
                val combined = FloatArray(h)
                for (j in 0 until h) combined[j] = ttsPadProj[j] + bosEmb[j]
                talkerInputs.add(combined)
            }

            val cpBuf = FloatArray(cfg.cpHiddenSize)
            for (t in 0 until refAudioFrames) {
                val combined = ttsPadProj.copyOf()
                val base = t * 16
                emb.talkerCodecEmbedding(refAudioCodes!![base].toInt(), codecBuf)
                for (j in 0 until h) combined[j] += codecBuf[j]
                for (g in 1 until 16) {
                    emb.cpCodecEmbedding(g - 1, refAudioCodes[base + g].toInt(), cpBuf)
                    for (j in 0 until cfg.cpHiddenSize) combined[j] += cpBuf[j]
                }
                talkerInputs.add(combined)
            }
        }

        val all = ArrayList<FloatArray>(roleEmbeds.size + talkerInputs.size + 1)
        all.addAll(roleEmbeds)
        all.addAll(talkerInputs)

        val trailing = ArrayList<FloatArray>()
        if (hasIcl) {
            trailing.add(ttsPadProj.copyOf())
        } else {
            emb.textEmbedding(tokenIds[3], textBuf)
            emb.textProjection(textBuf, projBuf)
            val bosEmb = FloatArray(h)
            emb.talkerCodecEmbedding(cfg.codecBosId, bosEmb)
            val combined = FloatArray(h)
            for (j in 0 until h) combined[j] = projBuf[j] + bosEmb[j]
            all.add(combined)

            for (i in 4 until tokenIds.size - 5) {
                emb.textEmbedding(tokenIds[i], textBuf)
                emb.textProjection(textBuf, projBuf)
                trailing.add(projBuf.copyOf())
            }
            trailing.add(ttsEosProj.copyOf())
        }

        val flat = FloatArray(all.size * h)
        for (i in all.indices) System.arraycopy(all[i], 0, flat, i * h, h)
        return PrefillBundle(flat, all.size, trailing)
    }

    private fun sampleToken(
        logits: FloatArray,
        cfg: QwenModelConfig,
        temperature: Float,
        topK: Int,
        repPenalty: Float,
        prevTokens: List<Int>,
    ): Int {
        val v = cfg.talkerVocabSize
        val probs = logits.copyOf()

        for (tok in prevTokens) {
            if (tok in 0 until v) {
                probs[tok] = if (probs[tok] > 0f) probs[tok] / repPenalty else probs[tok] * repPenalty
            }
        }
        for (i in cfg.cpVocabSize until v) {
            if (i != cfg.codecEosId) probs[i] = Float.NEGATIVE_INFINITY
        }
        if (temperature > 0f) {
            for (i in 0 until v) if (probs[i].isFinite()) probs[i] /= temperature
        }
        if (topK in 1 until v) {
            val sorted = probs.copyOf()
            sorted.sort()
            val thr = sorted[v - topK]
            for (i in 0 until v) if (probs[i] < thr) probs[i] = Float.NEGATIVE_INFINITY
        }
        return softmaxSample(probs)
    }

    private fun sampleTokenSimple(logits: FloatArray, vocabSize: Int, temperature: Float, topK: Int): Int {
        val probs = logits.copyOf()
        if (topK in 1 until vocabSize) {
            val sorted = probs.copyOf()
            sorted.sort()
            val thr = sorted[vocabSize - topK]
            for (i in 0 until vocabSize) if (probs[i] < thr) probs[i] = Float.NEGATIVE_INFINITY
        }
        if (temperature > 0f) {
            for (i in 0 until vocabSize) if (probs[i].isFinite()) probs[i] /= temperature
        }
        return softmaxSample(probs)
    }

    private fun softmaxSample(logits: FloatArray): Int {
        var max = Float.NEGATIVE_INFINITY
        for (x in logits) if (x > max) max = x
        var sum = 0.0
        for (i in logits.indices) {
            val e = if (logits[i].isFinite()) exp((logits[i] - max).toDouble()) else 0.0
            logits[i] = e.toFloat()
            sum += e
        }
        if (sum <= 0.0) return 0
        val r = Random.nextDouble() * sum
        var acc = 0.0
        for (i in logits.indices) {
            acc += logits[i]
            if (r < acc) return i
        }
        return logits.lastIndex
    }

    private fun mapLanguage(lang: String?): String {
        val l = (lang ?: "").trim().lowercase()
        return when {
            l.startsWith("it") -> "italian"
            l.startsWith("en") -> "english"
            l.startsWith("fr") -> "french"
            l.startsWith("es") -> "spanish"
            l.startsWith("de") -> "german"
            l.startsWith("pt") -> "portuguese"
            l.startsWith("ja") -> "japanese"
            l.startsWith("ko") -> "korean"
            l.startsWith("ru") -> "russian"
            l.startsWith("zh") -> "chinese"
            l == "sichuan_dialect" || l == "beijing_dialect" -> l
            else -> "auto"
        }
    }

    /** Copies only the trailing `dst.size` floats from a native OnnxTensor into a reusable array. */
    private fun copyLastFloats(tensor: OnnxTensor, dst: FloatArray) {
        val fb = tensor.floatBuffer.duplicate()
        val rem = fb.remaining()
        val skip = (rem - dst.size).coerceAtLeast(0)
        fb.position(fb.position() + skip)
        fb.get(dst, 0, minOf(rem - skip, dst.size))
    }
}
