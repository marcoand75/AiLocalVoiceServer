package dev.ailocalvoiceserver.android

import android.content.Context
import kotlinx.serialization.json.Json
import java.io.File

/**
 * Persists [EngineSettings] as JSON in the app's private storage.
 *
 * The desktop app uses %LOCALAPPDATA%\AiLocalVoiceServer\settings.json; on Android the
 * equivalent is filesDir/settings.json. SharedPreferences would cap us at flat
 * key/value pairs, which does not fit the nested llm/stt/tts shape.
 */
object SettingsStore {
    private const val FILE = "settings.json"

    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        prettyPrint = true
    }

    fun exists(context: Context): Boolean = File(context.filesDir, FILE).isFile

    fun load(context: Context): EngineSettings {
        val file = File(context.filesDir, FILE)
        if (!file.isFile) return EngineSettings()
        return runCatching { json.decodeFromString<EngineSettings>(file.readText()).sanitize() }
            .getOrElse { EngineSettings() }
    }

    fun save(context: Context, settings: EngineSettings) {
        runCatching { File(context.filesDir, FILE).writeText(json.encodeToString(settings.sanitize())) }
    }

    /** Drops the file, reverting to defaults. */
    fun reset(context: Context) {
        runCatching { File(context.filesDir, FILE).delete() }
    }
}