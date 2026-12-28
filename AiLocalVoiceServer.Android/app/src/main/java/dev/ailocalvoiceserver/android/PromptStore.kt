package dev.ailocalvoiceserver.android

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File

@Serializable
data class SystemPromptProfile(
    val id: String,
    val name: String,
    val description: String = "",
    val prompt: String,
)

@Serializable
data class PromptStoreState(
    val defaultId: String = "sparky",
    val prompts: List<SystemPromptProfile> = emptyList(),
)

/**
 * Local system prompt profiles persisted to filesDir/prompts.json (mirrors desktop IPromptStore).
 * Allows creating multiple personas, choosing a default, and selecting one per API call via
 * "system_prompt_id" on /v1/chat/completions or "system_prompt_id" / "prompt_id" on /v1/voice/chat.
 */
object PromptStore {
    private const val FILE = "prompts.json"
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        prettyPrint = true
    }

    private val defaultPrompts = listOf(
        SystemPromptProfile(
            id = "sparky",
            name = "Sparky (Assistente vocale)",
            description = "Risposte brevi e naturali pensate per essere pronunciate ad alta voce.",
            prompt = ApiServer.DEFAULT_SYSTEM_PROMPT,
        ),
        SystemPromptProfile(
            id = "concise",
            name = "Tecnico conciso",
            description = "Risposte dirette, precise e senza giri di parole.",
            prompt = "Sei un assistente tecnico preciso e pragmatico. Rispondi in italiano con chiarezza, evitando giri di parole inutili. Se non sei sicuro di un dato, dichiaralo chiaramente.",
        ),
        SystemPromptProfile(
            id = "translator",
            name = "Traduttore IT ↔ EN",
            description = "Traduce fedelmente tra italiano e inglese senza commenti aggiuntivi.",
            prompt = "Sei un traduttore esperto tra italiano e inglese. Traduci fedelmente il testo ricevuto nell'altra lingua, restituendo solo la traduzione senza spiegazioni.",
        ),
    )

    @Volatile
    private var cached: PromptStoreState? = null
    private val lock = Any()

    fun load(context: Context): PromptStoreState = synchronized(lock) {
        cached?.let { return it }
        val file = File(context.filesDir, FILE)
        val state = if (file.isFile) {
            runCatching { json.decodeFromString<PromptStoreState>(file.readText()) }
                .getOrNull()
                ?.takeIf { it.prompts.isNotEmpty() }
                ?: PromptStoreState("sparky", defaultPrompts)
        } else {
            PromptStoreState("sparky", defaultPrompts)
        }
        val normalized = normalize(state)
        if (!file.isFile) persist(context, normalized)
        cached = normalized
        normalized
    }

    fun get(context: Context, id: String?): SystemPromptProfile? {
        if (id.isNullOrBlank()) return null
        val key = id.trim()
        return load(context).prompts.firstOrNull { it.id.equals(key, ignoreCase = true) }
    }

    fun getDefault(context: Context): SystemPromptProfile {
        val st = load(context)
        return st.prompts.firstOrNull { it.id.equals(st.defaultId, ignoreCase = true) }
            ?: st.prompts.first()
    }

    fun resolve(context: Context, promptId: String?, fallbackPrompt: String?): String {
        get(context, promptId)?.let { return it.prompt }
        if (!fallbackPrompt.isNullOrBlank()) return fallbackPrompt
        return getDefault(context).prompt
    }

    fun create(context: Context, raw: SystemPromptProfile, setAsDefault: Boolean = false): SystemPromptProfile =
        synchronized(lock) {
            val st = load(context)
            val cleanName = raw.name.trim().ifEmpty { throw IllegalArgumentException("Il nome del profilo è obbligatorio.") }
            val cleanPrompt = raw.prompt.trim().ifEmpty { throw IllegalArgumentException("Il testo del prompt è obbligatorio.") }
            val baseSlug = slugify(raw.id.ifBlank { cleanName })
            val id = ensureUniqueId(st.prompts, baseSlug)
            val created = SystemPromptProfile(
                id = id,
                name = cleanName.take(80),
                description = raw.description.trim().take(180),
                prompt = cleanPrompt.take(4000),
            )
            val next = st.copy(
                defaultId = if (setAsDefault) id else st.defaultId,
                prompts = st.prompts + created,
            )
            saveState(context, next)
            created
        }

    fun update(context: Context, id: String, raw: SystemPromptProfile): SystemPromptProfile =
        synchronized(lock) {
            val st = load(context)
            val idx = st.prompts.indexOfFirst { it.id.equals(id, ignoreCase = true) }
            if (idx < 0) throw NoSuchElementException("Profilo '$id' non trovato.")
            val cleanName = raw.name.trim().ifEmpty { throw IllegalArgumentException("Il nome del profilo è obbligatorio.") }
            val cleanPrompt = raw.prompt.trim().ifEmpty { throw IllegalArgumentException("Il testo del prompt è obbligatorio.") }
            val current = st.prompts[idx]
            val updated = current.copy(
                name = cleanName.take(80),
                description = raw.description.trim().take(180),
                prompt = cleanPrompt.take(4000),
            )
            val list = st.prompts.toMutableList()
            list[idx] = updated
            saveState(context, st.copy(prompts = list))
            updated
        }

    fun setDefault(context: Context, id: String): SystemPromptProfile = synchronized(lock) {
        val st = load(context)
        val match = st.prompts.firstOrNull { it.id.equals(id, ignoreCase = true) }
            ?: throw NoSuchElementException("Profilo '$id' non trovato.")
        saveState(context, st.copy(defaultId = match.id))
        match
    }

    fun delete(context: Context, id: String): Boolean = synchronized(lock) {
        val st = load(context)
        if (st.prompts.size <= 1) throw IllegalStateException("Impossibile eliminare l'ultimo profilo rimasto.")
        val target = st.prompts.firstOrNull { it.id.equals(id, ignoreCase = true) } ?: return false
        val remaining = st.prompts.filterNot { it.id == target.id }
        val newDefault = if (st.defaultId == target.id) remaining.first().id else st.defaultId
        saveState(context, PromptStoreState(newDefault, remaining))
        true
    }

    private fun saveState(context: Context, state: PromptStoreState) {
        val normalized = normalize(state)
        persist(context, normalized)
        cached = normalized
    }

    private fun persist(context: Context, state: PromptStoreState) {
        runCatching {
            val file = File(context.filesDir, FILE)
            val tmp = File(context.filesDir, "$FILE.tmp")
            tmp.writeText(json.encodeToString(state))
            tmp.renameTo(file)
        }
    }

    private fun normalize(state: PromptStoreState): PromptStoreState {
        val list = if (state.prompts.isEmpty()) defaultPrompts else state.prompts
        val def = list.firstOrNull { it.id.equals(state.defaultId, ignoreCase = true) }?.id ?: list.first().id
        return PromptStoreState(def, list)
    }

    private fun ensureUniqueId(list: List<SystemPromptProfile>, base: String): String {
        if (list.none { it.id.equals(base, ignoreCase = true) }) return base
        for (i in 2..999) {
            val cand = "$base-$i"
            if (list.none { it.id.equals(cand, ignoreCase = true) }) return cand
        }
        return "$base-${System.currentTimeMillis() % 10000}"
    }

    private fun slugify(raw: String): String =
        raw.lowercase().replace(Regex("[^a-z0-9]+"), "-").trim('-').take(36).ifEmpty { "prompt" }
}
