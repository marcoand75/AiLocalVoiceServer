package dev.ailocalvoiceserver.android

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.int
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.io.File
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.FloatBuffer
import java.nio.channels.FileChannel
import kotlin.math.exp

internal data class QwenModelConfig(
    val hiddenSize: Int = 1024,
    val textHiddenSize: Int = 2048,
    val talkerVocabSize: Int = 3072,
    val talkerLayers: Int = 28,
    val talkerKvHeads: Int = 8,
    val talkerHeadDim: Int = 128,
    val codecEosId: Int = 2150,
    val codecThinkId: Int = 2154,
    val codecNoThinkId: Int = 2155,
    val codecThinkBosId: Int = 2156,
    val codecThinkEosId: Int = 2157,
    val codecPadId: Int = 2148,
    val codecBosId: Int = 2149,
    val cpVocabSize: Int = 2048,
    val cpLayers: Int = 5,
    val cpKvHeads: Int = 8,
    val cpHeadDim: Int = 128,
    val cpHiddenSize: Int = 1024,
    val ttsBosId: Int = 151672,
    val ttsEosId: Int = 151673,
    val ttsPadId: Int = 151671,
    val languageIds: Map<String, Int> = mapOf(
        "chinese" to 2055, "english" to 2050, "german" to 2053,
        "italian" to 2070, "portuguese" to 2071, "spanish" to 2054,
        "japanese" to 2058, "korean" to 2064, "french" to 2061, "russian" to 2069,
    ),
)

/**
 * Low-RAM loader for Qwen3-TTS Base INT4 .npy embeddings.
 * Memory-maps text_embedding.npy (1.24 GB!) directly via FileChannel so it consumes
 * ~0 MB of Java heap while supporting instant random-access row lookups.
 */
internal class QwenEmbeddings(private val embeddingsDir: File) : AutoCloseable {
    val config: QwenModelConfig

    private val textEmbedRaf: RandomAccessFile
    private val textEmbedBuf: FloatBuffer
    private val textEmbedDim: Int
    private val textEmbedRows: Int

    private val fc1Weight: FloatArray
    private val fc1Rows: Int
    private val fc1Cols: Int
    private val fc1Bias: FloatArray

    private val fc2Weight: FloatArray
    private val fc2Rows: Int
    private val fc2Cols: Int
    private val fc2Bias: FloatArray

    private val talkerCodec: FloatArray
    private val talkerCodecRows: Int
    private val talkerCodecCols: Int

    private val cpCodecs: Array<FloatArray>
    private val cpCols: Int

    init {
        val cfgFile = File(embeddingsDir, "config.json")
        config = if (cfgFile.isFile) parseConfig(cfgFile.readText(Charsets.UTF_8)) else QwenModelConfig()

        // Memory-map text_embedding.npy (zero heap allocation for 1.24 GB!).
        val teFile = File(embeddingsDir, "text_embedding.npy")
        textEmbedRaf = RandomAccessFile(teFile, "r")
        val teHdr = readNpyHeader(textEmbedRaf)
        textEmbedRows = teHdr.shape[0]
        textEmbedDim = teHdr.shape[1]
        val mapped = textEmbedRaf.channel.map(
            FileChannel.MapMode.READ_ONLY,
            teHdr.dataOffset,
            teHdr.shape[0].toLong() * teHdr.shape[1].toLong() * 4L,
        )
        mapped.order(ByteOrder.LITTLE_ENDIAN)
        textEmbedBuf = mapped.asFloatBuffer()

        val fc1 = readNpyFloat(File(embeddingsDir, "text_projection_fc1_weight.npy"))
        fc1Weight = fc1.data; fc1Rows = fc1.shape[0]; fc1Cols = fc1.shape[1]
        fc1Bias = readNpyFloat(File(embeddingsDir, "text_projection_fc1_bias.npy")).data

        val fc2 = readNpyFloat(File(embeddingsDir, "text_projection_fc2_weight.npy"))
        fc2Weight = fc2.data; fc2Rows = fc2.shape[0]; fc2Cols = fc2.shape[1]
        fc2Bias = readNpyFloat(File(embeddingsDir, "text_projection_fc2_bias.npy")).data

        val tc = readNpyFloat(File(embeddingsDir, "talker_codec_embedding.npy"))
        talkerCodec = tc.data; talkerCodecRows = tc.shape[0]; talkerCodecCols = tc.shape[1]

        var detectedCpCols = 1024
        cpCodecs = Array(15) { g ->
            val arr = readNpyFloat(File(embeddingsDir, "cp_codec_embedding_$g.npy"))
            if (g == 0) detectedCpCols = arr.shape[1]
            arr.data
        }
        cpCols = detectedCpCols
    }

    fun textEmbedding(tokenId: Int, out: FloatArray) {
        val safe = tokenId.coerceIn(0, textEmbedRows - 1)
        val base = safe * textEmbedDim
        for (i in 0 until textEmbedDim) out[i] = textEmbedBuf.get(base + i)
    }

    /** output = fc2(silu(fc1(input))) */
    fun textProjection(input: FloatArray, out: FloatArray) {
        val hidden = FloatArray(fc1Rows)
        for (i in 0 until fc1Rows) {
            var sum = fc1Bias[i]
            val rowOff = i * fc1Cols
            for (j in 0 until fc1Cols) sum += fc1Weight[rowOff + j] * input[j]
            hidden[i] = sum / (1.0f + exp(-sum))
        }
        for (i in 0 until fc2Rows) {
            var sum = fc2Bias[i]
            val rowOff = i * fc2Cols
            for (j in 0 until fc2Cols) sum += fc2Weight[rowOff + j] * hidden[j]
            out[i] = sum
        }
    }

    fun talkerCodecEmbedding(tokenId: Int, out: FloatArray) {
        val safe = tokenId.coerceIn(0, talkerCodecRows - 1)
        System.arraycopy(talkerCodec, safe * talkerCodecCols, out, 0, talkerCodecCols)
    }

    fun cpCodecEmbedding(groupIdx: Int, tokenId: Int, out: FloatArray) {
        val table = cpCodecs[groupIdx]
        val rows = table.size / cpCols
        val safe = tokenId.coerceIn(0, rows - 1)
        System.arraycopy(table, safe * cpCols, out, 0, cpCols)
    }

    override fun close() {
        runCatching { textEmbedRaf.close() }
    }

    private data class NpyHeader(val shape: IntArray, val dataOffset: Long)
    private data class NpyArray(val shape: IntArray, val data: FloatArray)

    private fun readNpyHeader(raf: RandomAccessFile): NpyHeader {
        raf.seek(0)
        val magic = ByteArray(6)
        raf.readFully(magic)
        val major = raf.readUnsignedByte()
        raf.readUnsignedByte() // minor
        val headerLen = if (major == 1) {
            val b0 = raf.readUnsignedByte()
            val b1 = raf.readUnsignedByte()
            b0 or (b1 shl 8)
        } else {
            val b = ByteArray(4)
            raf.readFully(b)
            ByteBuffer.wrap(b).order(ByteOrder.LITTLE_ENDIAN).int
        }
        val hdrBytes = ByteArray(headerLen)
        raf.readFully(hdrBytes)
        val hdrStr = String(hdrBytes, Charsets.US_ASCII)
        val match = Regex("""'shape':\s*\(([^)]*)\)""").find(hdrStr)
            ?: throw IllegalArgumentException("Invalid .npy header: $hdrStr")
        val dims = match.groupValues[1]
            .split(",")
            .map { it.trim() }
            .filter { it.isNotEmpty() }
            .map { it.toInt() }
            .toIntArray()
        return NpyHeader(dims, raf.filePointer)
    }

    private fun readNpyFloat(file: File): NpyArray {
        RandomAccessFile(file, "r").use { raf ->
            val hdr = readNpyHeader(raf)
            var count = 1
            for (d in hdr.shape) count *= d
            val bytes = ByteArray(count * 4)
            raf.readFully(bytes)
            val floats = FloatArray(count)
            ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer().get(floats)
            return NpyArray(hdr.shape, floats)
        }
    }

    private fun parseConfig(text: String): QwenModelConfig {
        return runCatching {
            val root = Json.parseToJsonElement(text).jsonObject
            val t = root["talker"]!!.jsonObject
            val cp = root["code_predictor"]!!.jsonObject
            val tts = root["tts"]!!.jsonObject
            val langs = root["language_ids"]?.jsonObject?.entries?.associate {
                it.key to it.value.jsonPrimitive.int
            } ?: QwenModelConfig().languageIds
            QwenModelConfig(
                hiddenSize = t["hidden_size"]!!.jsonPrimitive.int,
                textHiddenSize = t["text_hidden_size"]!!.jsonPrimitive.int,
                talkerVocabSize = t["vocab_size"]!!.jsonPrimitive.int,
                talkerLayers = t["num_hidden_layers"]!!.jsonPrimitive.int,
                talkerKvHeads = t["num_key_value_heads"]!!.jsonPrimitive.int,
                talkerHeadDim = t["head_dim"]!!.jsonPrimitive.int,
                codecEosId = t["codec_eos_token_id"]!!.jsonPrimitive.int,
                codecThinkId = t["codec_think_id"]!!.jsonPrimitive.int,
                codecNoThinkId = t["codec_nothink_id"]!!.jsonPrimitive.int,
                codecThinkBosId = t["codec_think_bos_id"]!!.jsonPrimitive.int,
                codecThinkEosId = t["codec_think_eos_id"]!!.jsonPrimitive.int,
                codecPadId = t["codec_pad_id"]!!.jsonPrimitive.int,
                codecBosId = t["codec_bos_id"]!!.jsonPrimitive.int,
                cpVocabSize = cp["vocab_size"]!!.jsonPrimitive.int,
                cpLayers = cp["num_hidden_layers"]!!.jsonPrimitive.int,
                cpKvHeads = cp["num_key_value_heads"]!!.jsonPrimitive.int,
                cpHeadDim = cp["head_dim"]!!.jsonPrimitive.int,
                cpHiddenSize = cp["hidden_size"]!!.jsonPrimitive.int,
                ttsBosId = tts["tts_bos_token_id"]!!.jsonPrimitive.int,
                ttsEosId = tts["tts_eos_token_id"]!!.jsonPrimitive.int,
                ttsPadId = tts["tts_pad_token_id"]!!.jsonPrimitive.int,
                languageIds = langs,
            )
        }.getOrDefault(QwenModelConfig())
    }
}
