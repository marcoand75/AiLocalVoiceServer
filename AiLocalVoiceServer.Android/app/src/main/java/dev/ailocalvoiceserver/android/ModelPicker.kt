package dev.ailocalvoiceserver.android

import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.documentfile.provider.DocumentFile
import java.io.File

/**
 * Picks the model files through the Storage Access Framework (no "all files" permission):
 * the user chooses the folder that contains the GGUFs, the app lists them and copies the
 * selected ones to its private storage, because llama.cpp needs real paths.
 */
object ModelPicker {

    private const val PREFS = "ailocal_models"
    private const val KEY_TREE = "tree_uri"

    data class Entry(val name: String, val uri: Uri, val size: Long)

    fun saveTree(context: Context, uri: Uri) {
        try {
            context.contentResolver.takePersistableUriPermission(
                uri,
                Intent.FLAG_GRANT_READ_URI_PERMISSION,
            )
        } catch (_: Throwable) {
            // Some providers do not support persistable permissions: the session still works.
        }
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_TREE, uri.toString())
            .apply()
    }

    fun loadTree(context: Context): Uri? {
        val raw = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .getString(KEY_TREE, null) ?: return null
        return Uri.parse(raw)
    }

    /** Every `.gguf` file in the chosen folder (name + content URI + size). */
    fun listGguf(context: Context, tree: Uri): List<Entry> {
        val root = DocumentFile.fromTreeUri(context, tree) ?: return emptyList()
        return root.listFiles()
            .asSequence()
            .filter { it.isFile && (it.name ?: "").endsWith(".gguf", ignoreCase = true) }
            .map { Entry(it.name ?: "model.gguf", it.uri, it.length()) }
            .sortedBy { it.name.lowercase() }
            .toList()
    }

    /** Picks the model (not the projector) among the files. */
    fun guessModel(files: List<Entry>): Entry? =
        files.firstOrNull { it.name.contains("omni", true) && !it.name.contains("mmproj", true) }
            ?: files.firstOrNull { !it.name.contains("mmproj", true) }

    /** Picks the projector among the files. */
    fun guessMmproj(files: List<Entry>): Entry? =
        files.firstOrNull { it.name.contains("mmproj", true) }

    /**
     * Copies the file to `filesDir/models` (if it is not already there) and returns the
     * real path, the only thing the native loader can open.
     */
    fun copyToApp(context: Context, entry: Entry): String? {
        val dir = File(context.filesDir, "models")
        if (!dir.exists() && !dir.mkdirs()) return null

        val destination = File(dir, entry.name)
        if (destination.isFile && destination.length() == entry.size) {
            return destination.absolutePath
        }

        return try {
            context.contentResolver.openInputStream(entry.uri)?.use { input ->
                destination.outputStream().use { output -> input.copyTo(output) }
            } ?: return null
            destination.absolutePath
        } catch (e: Throwable) {
            android.util.Log.w("ModelPicker", "copy of ${entry.name} failed", e)
            null
        }
    }
}