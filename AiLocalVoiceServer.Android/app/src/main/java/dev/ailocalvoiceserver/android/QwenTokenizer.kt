package dev.ailocalvoiceserver.android

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.int
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.io.File

/**
 * GPT-2 byte-level BPE tokenizer matching ElBruno.QwenTTS / HuggingFace Qwen2Tokenizer.
 * Reads vocab.json and merges.txt from QwenTTS-Base-int4/tokenizer/.
 */
internal class QwenTokenizer(tokenizerDir: File) {
    companion object {
        const val IM_START_ID = 151644
        const val IM_END_ID = 151645
        const val END_OF_TEXT_ID = 151643
        const val AUDIO_START_ID = 151669
        const val AUDIO_END_ID = 151670
        const val TTS_PAD_ID = 151671
        const val TTS_BOS_ID = 151672
        const val TTS_EOD_ID = 151673
        const val TTS_BOS_SINGLE_ID = 151674
        const val AUDIO_PAD_ID = 151675

        private val SPECIAL_TOKENS = linkedMapOf(
            "<|endoftext|>" to END_OF_TEXT_ID,
            "<|im_start|>" to IM_START_ID,
            "<|im_end|>" to IM_END_ID,
            "<|audio_start|>" to AUDIO_START_ID,
            "<|audio_end|>" to AUDIO_END_ID,
            "<tts_pad>" to TTS_PAD_ID,
            "<tts_text_bos>" to TTS_BOS_ID,
            "<tts_text_eod>" to TTS_EOD_ID,
            "<tts_text_bos_single>" to TTS_BOS_SINGLE_ID,
            "<|audio_pad|>" to AUDIO_PAD_ID,
        )

        private val SPECIAL_REGEX = Regex(
            SPECIAL_TOKENS.keys.joinToString("|") { Regex.escape(it) }
        )

        // GPT-2 / Qwen2 pre-tokenization pattern.
        private val GPT2_PATTERN = Regex(
            "(?i:'s|'t|'re|'ve|'m|'ll|'d)|[^\\r\\n\\p{L}\\p{N}]?\\p{L}+|\\p{N}{1,3}| ?[^\\s\\p{L}\\p{N}]+[\\r\\n]*|\\s*[\\r\\n]+|\\s+(?!\\S)|\\s+"
        )

        private val BYTE_TO_CHAR: Array<String> = buildByteToChar()

        private fun buildByteToChar(): Array<String> {
            val bs = mutableListOf<Int>()
            for (b in '!'.code..'~'.code) bs.add(b)
            for (b in '¡'.code..'¬'.code) bs.add(b)
            for (b in '®'.code..'ÿ'.code) bs.add(b)
            val cs = bs.toMutableList()
            var n = 0
            for (b in 0..255) {
                if (b !in bs) {
                    bs.add(b)
                    cs.add(256 + n)
                    n++
                }
            }
            val map = Array(256) { "" }
            for (i in bs.indices) map[bs[i]] = cs[i].toChar().toString()
            return map
        }
    }

    private val vocab: Map<String, Int>
    private val bpeRanks: Map<Pair<String, String>, Int>
    private val cache = HashMap<String, List<String>>()

    init {
        val vocabFile = File(tokenizerDir, "vocab.json")
        val mergesFile = File(tokenizerDir, "merges.txt")
        if (!vocabFile.isFile) throw IllegalArgumentException("vocab.json missing in ${tokenizerDir.absolutePath}")
        if (!mergesFile.isFile) throw IllegalArgumentException("merges.txt missing in ${tokenizerDir.absolutePath}")

        val parsed = Json.parseToJsonElement(vocabFile.readText(Charsets.UTF_8)).jsonObject
        val vMap = HashMap<String, Int>(parsed.size * 2)
        for ((k, v) in parsed) vMap[k] = v.jsonPrimitive.int
        vocab = vMap

        val ranks = HashMap<Pair<String, String>, Int>(200_000)
        var rank = 0
        mergesFile.forEachLine(Charsets.UTF_8) { raw ->
            val line = raw.trim()
            if (line.isEmpty() || line.startsWith("#")) return@forEachLine
            val sp = line.indexOf(' ')
            if (sp > 0 && sp < line.length - 1) {
                ranks[line.substring(0, sp) to line.substring(sp + 1)] = rank++
            }
        }
        bpeRanks = ranks
    }

    fun encode(text: String): IntArray {
        if (text.isEmpty()) return IntArray(0)
        val out = ArrayList<Int>(text.length / 2 + 8)
        var cursor = 0
        for (m in SPECIAL_REGEX.findAll(text)) {
            if (m.range.first > cursor) {
                encodePlain(text.substring(cursor, m.range.first), out)
            }
            SPECIAL_TOKENS[m.value]?.let { out.add(it) }
            cursor = m.range.last + 1
        }
        if (cursor < text.length) {
            encodePlain(text.substring(cursor), out)
        }
        return out.toIntArray()
    }

    fun buildCustomVoicePrompt(text: String): IntArray {
        return encode("<|im_start|>assistant\n$text<|im_end|>\n<|im_start|>assistant\n")
    }

    private fun encodePlain(segment: String, out: MutableList<Int>) {
        for (m in GPT2_PATTERN.findAll(segment)) {
            val utf8 = m.value.toByteArray(Charsets.UTF_8)
            val sb = StringBuilder(utf8.size)
            for (b in utf8) sb.append(BYTE_TO_CHAR[b.toInt() and 0xFF])
            val piece = sb.toString()
            for (tok in bpe(piece)) {
                vocab[tok]?.let { out.add(it) }
            }
        }
    }

    private fun bpe(token: String): List<String> {
        cache[token]?.let { return it }
        if (token.length <= 1) return listOf(token)

        var word = token.map { it.toString() }
        while (word.size > 1) {
            var bestRank = Int.MAX_VALUE
            var bestPair: Pair<String, String>? = null
            for (i in 0 until word.size - 1) {
                val p = word[i] to word[i + 1]
                val r = bpeRanks[p]
                if (r != null && r < bestRank) {
                    bestRank = r
                    bestPair = p
                }
            }
            if (bestPair == null) break

            val first = bestPair.first
            val second = bestPair.second
            val merged = ArrayList<String>(word.size)
            var i = 0
            while (i < word.size) {
                if (i < word.size - 1 && word[i] == first && word[i + 1] == second) {
                    merged.add(first + second)
                    i += 2
                } else {
                    merged.add(word[i])
                    i += 1
                }
            }
            word = merged
        }
        if (cache.size < 4096) cache[token] = word
        return word
    }
}
