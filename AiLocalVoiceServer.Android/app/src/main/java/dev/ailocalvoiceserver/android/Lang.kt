package dev.ailocalvoiceserver.android

import android.content.Context
import kotlinx.serialization.json.Json

/**
 * The language of the app: one JSON file per language in assets/i18n (flat keys).
 * The same files as the dashboard, so the two stay aligned.
 */
object Lang {

    private var dict: Map<String, String> = emptyMap()
    var code: String = "it"
        private set

    fun load(context: Context, code: String) {
        this.code = if (code == "en") "en" else "it"
        dict = try {
            val text = context.assets.open("i18n/${this.code}.json").bufferedReader().readText()
            Json { ignoreUnknownKeys = true }.decodeFromString<Map<String, String>>(text)
        } catch (_: Throwable) {
            emptyMap()
        }
    }

    fun s(key: String, fallback: String = ""): String =
        dict[key]?.takeIf { it.isNotEmpty() } ?: fallback
}