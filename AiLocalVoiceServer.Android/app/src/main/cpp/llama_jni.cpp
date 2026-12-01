// JNI bridge between the Android app and llama.cpp (LFM3-Omni-2B).
//
// Chat, speech recognition and speech synthesis all run in-process:
//   - chat: llama + the model chat template
//   - ASR:  mtmd audio bitmap + "Perform ASR in <lang>." prompt
//   - TTS:  the "tts" chat template + mtmd_helper_gen_audio (the same API as llama-tts)
//
// Messages are passed as "role\tcontent" lines (no JSON parser here).

#include <jni.h>
#include <android/log.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dlfcn.h>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <utility>
#include <vector>

#include "llama.h"
#include "mtmd.h"
#include "mtmd-helper.h"
#include "ggml.h"
#include "ggml-backend.h"
#include "common/chat.h"
#include "gguf_probe.h"

#define TAG "ailocal_llama"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__)

namespace {

std::mutex g_mutex;   // one llama context: one turn at a time

std::string g_model_path;
std::string g_mmproj_path;

llama_model * g_model = nullptr;
llama_context * g_ctx = nullptr;
mtmd_context * g_mtmd = nullptr;
const llama_vocab * g_vocab = nullptr;

int g_n_threads = 4;
int g_n_ctx = 8192;
bool g_loaded = false;

// Which context configuration survived the fallback chain ("fa+q8_0", "fa+f16", "f16").
std::string g_ctx_cfg;

// Runtime backend facts, filled after the backends are loaded and kept in sync
// with what the model really uses: the GPU backend is a plugin (GGML_BACKEND_DL),
// so "the .so is bundled" does not mean "the GPU works".
int         g_ngl = 0;            // layers really offloaded (0 = CPU)
bool        g_has_gpu = false;    // a ggml GPU device was found
bool        g_fallback = false;   // the GPU was requested but could not be used
std::string g_gpu_name;           // "Vulkan", "OpenCL", ...
std::string g_gpu_desc;           // the device name, e.g. "Adreno (TM) 740"
std::string g_devices;            // every device, comma separated
std::string g_fallback_reason;    // why the GPU was dropped

// Statistics of the last chat turn (tokens generated and wall time).
int64_t g_last_tokens = 0;
int64_t g_last_ms = 0;
int64_t g_last_prompt_tokens = 0;

// Directory of the loaded libailocal_llama.so, i.e. the app's native lib dir.
// GGML_BACKEND_DL looks for libggml-*.so next to the executable and in the cwd;
// on Android neither is the app lib dir, so the path must be passed explicitly.
std::string currentLibDir() {
    Dl_info info;
    if (dladdr(reinterpret_cast<const void *>(&currentLibDir), &info) != 0 && info.dli_fname) {
        std::string path = info.dli_fname;
        const size_t slash = path.find_last_of('/');
        if (slash != std::string::npos) return path.substr(0, slash);
    }
    return {};
}

std::string jstringToStd(JNIEnv * env, jstring value) {
    if (value == nullptr) return {};
    const char * chars = env->GetStringUTFChars(value, nullptr);
    std::string out(chars ? chars : "");
    env->ReleaseStringUTFChars(value, chars);
    return out;
}

// The tokenizer can emit byte-fallback tokens: the text of a turn is not always
// valid UTF-8. NewStringUTF expects Modified UTF-8 and aborts the whole process
// on invalid input ("JNI DETECTED ERROR IN APPLICATION"), so the invalid bytes
// are replaced with U+FFFD before the string crosses the JNI boundary.
std::string sanitizeUtf8(const std::string & in) {
    static const char * kReplacement = "\xEF\xBF\xBD";
    std::string out;
    out.reserve(in.size());
    size_t i = 0;
    while (i < in.size()) {
        const unsigned char c = (unsigned char) in[i];
        size_t len = 0;
        uint32_t cp = 0;
        if (c < 0x80) {
            len = 1;
            cp = c;
        } else if ((c & 0xE0) == 0xC0) {
            len = 2;
            cp = c & 0x1Fu;
        } else if ((c & 0xF0) == 0xE0) {
            len = 3;
            cp = c & 0x0Fu;
        } else if ((c & 0xF8) == 0xF0) {
            len = 4;
            cp = c & 0x07u;
        }
        bool ok = len > 0 && i + len <= in.size();
        if (ok) {
            for (size_t k = 1; k < len; k++) {
                const unsigned char cc = (unsigned char) in[i + k];
                if ((cc & 0xC0) != 0x80) {
                    ok = false;
                    break;
                }
                cp = (cp << 6) | (cc & 0x3Fu);
            }
        }
        // Overlong encodings, surrogates and out-of-range code points are invalid too.
        if (ok && ((len == 2 && cp < 0x80) || (len == 3 && cp < 0x800) || (len == 4 && cp < 0x10000) ||
                   cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF))) {
            ok = false;
        }
        if (!ok) {
            out += kReplacement;
            i++;
            continue;
        }
        out.append(in, i, len);
        i += len;
    }
    return out;
}

jstring stdToJstring(JNIEnv * env, const std::string & value) {
    return env->NewStringUTF(sanitizeUtf8(value).c_str());
}

// ---------------------------------------------------------------- base64

std::string b64encode(const uint8_t * data, size_t len) {
    static const char * tbl = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    out.reserve((len + 2) / 3 * 4);
    size_t i = 0;
    while (i + 3 <= len) {
        uint32_t n = ((uint32_t)data[i] << 16) | ((uint32_t)data[i + 1] << 8) | data[i + 2];
        out += tbl[(n >> 18) & 63];
        out += tbl[(n >> 12) & 63];
        out += tbl[(n >> 6) & 63];
        out += tbl[n & 63];
        i += 3;
    }
    size_t rest = len - i;
    if (rest == 1) {
        uint32_t n = (uint32_t)data[i] << 16;
        out += tbl[(n >> 18) & 63];
        out += tbl[(n >> 12) & 63];
        out += "==";
    } else if (rest == 2) {
        uint32_t n = ((uint32_t)data[i] << 16) | ((uint32_t)data[i + 1] << 8);
        out += tbl[(n >> 18) & 63];
        out += tbl[(n >> 12) & 63];
        out += tbl[(n >> 6) & 63];
        out += '=';
    }
    return out;
}

std::vector<uint8_t> b64decode(const std::string & in) {
    static int T[256];
    static bool init = false;
    if (!init) {
        for (int i = 0; i < 256; i++) T[i] = -1;
        const char * tbl = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        for (int i = 0; i < 64; i++) T[(uint8_t)tbl[i]] = i;
        init = true;
    }
    std::vector<uint8_t> out;
    out.reserve(in.size() * 3 / 4);
    uint32_t val = 0;
    int bits = 0;
    for (char c : in) {
        if (c == '=') break;
        int d = T[(uint8_t)c];
        if (d < 0) continue;
        val = (val << 6) | (uint32_t)d;
        bits += 6;
        if (bits >= 8) {
            bits -= 8;
            out.push_back((uint8_t)((val >> bits) & 0xFF));
        }
    }
    return out;
}

// ---------------------------------------------------------------- helpers

std::string languageName(const std::string & code) {
    if (code.empty()) return "Italian";
    if (code == "it") return "Italian";
    if (code == "en") return "English";
    if (code == "fr") return "French";
    if (code == "es") return "Spanish";
    if (code == "de") return "German";
    if (code == "pt") return "Portuguese";
    if (code == "ja") return "Japanese";
    if (code == "ko") return "Korean";
    if (code == "ru") return "Russian";
    if (code == "zh") return "Chinese";
    return code;
}

void clearKV() {
    llama_memory_t memory = llama_get_memory(g_ctx);
    if (memory) llama_memory_clear(memory, true);
}

std::vector<llama_token> tokenize(const std::string & text, bool add_bos) {
    std::vector<llama_token> tokens(text.size() + 8);
    int n = llama_tokenize(g_vocab, text.c_str(), (int) text.size(),
                           tokens.data(), (int) tokens.size(), add_bos, true);
    if (n < 0) {
        tokens.resize(-n);
        n = llama_tokenize(g_vocab, text.c_str(), (int) text.size(),
                           tokens.data(), (int) tokens.size(), add_bos, true);
    }
    tokens.resize(n);
    return tokens;
}

// Decode a prompt of any length. llama_decode rejects a batch larger than n_batch,
// so a long history is split into n_batch-sized chunks (the scheduler then splits
// each chunk into n_ubatch pieces).
bool decodeAll(std::vector<llama_token> & tokens) {
    const size_t n_batch = llama_n_batch(g_ctx);
    size_t done = 0;
    while (done < tokens.size()) {
        const int n = (int) std::min(n_batch, tokens.size() - done);
        llama_batch batch = llama_batch_get_one(tokens.data() + done, n);
        if (llama_decode(g_ctx, batch) != 0) return false;
        done += (size_t) n;
    }
    return true;
}

// TEMP DEBUG: dump dei token e delle logit top-5 per confrontare il device
// con la replica PC (jni_repro.exe). Da rimuovere a diagnosi chiusa.
void dumpDebug(const std::vector<llama_token> & tokens) {
    // Hidden state finale (embeddings): se e' ~0 il collasso e' dentro il modello.
    {
        const float * emb = llama_get_embeddings_ith(g_ctx, -1);
        if (emb) {
            float mx = 0.0f;
            for (int i = 0; i < 8; i++) LOGI("DBG emb[%d]=%.6f", i, emb[i]);
            for (int i = 0; i < 2048; i++) { const float a = emb[i] < 0 ? -emb[i] : emb[i]; if (a > mx) mx = a; }
            LOGI("DBG emb maxabs(first 2048)=%.6f", mx);
        } else {
            LOGI("DBG emb null");
        }
    }
    LOGI("DBG n_tokens=%d", (int) tokens.size());
    for (size_t i = 0; i < tokens.size() && i < 12; i++) {
        LOGI("DBG tok[%d]=%d", (int) i, tokens[i]);
    }
    const float * logits = llama_get_logits_ith(g_ctx, -1);
    if (!logits) { LOGI("DBG no logits"); return; }
    const int n_vocab = llama_vocab_n_tokens(g_vocab);
    std::vector<std::pair<float, int>> v((size_t) n_vocab);
    for (int i = 0; i < n_vocab; i++) v[(size_t) i] = {logits[i], i};
    std::partial_sort(v.begin(), v.begin() + 5, v.end(), std::greater<std::pair<float, int>>());
    for (int i = 0; i < 5; i++) {
        char p[64];
        int32_t m = llama_token_to_piece(g_vocab, v[(size_t) i].second, p, (int32_t) sizeof(p), 0, false);
        LOGI("DBG top%d: [%d:'%.*s' %.4f]", i, v[(size_t) i].second, m > 0 ? m : 0, p, v[(size_t) i].first);
    }
}

std::string buildChatPrompt(const std::string & system,
                            const std::vector<std::string> & roles,
                            const std::vector<std::string> & contents) {
    std::string prompt;
    if (!system.empty()) prompt += "<|im_start|>system\n" + system + "<|im_end|>\n";
    for (size_t i = 0; i < roles.size(); i++) {
        if (roles[i] == "assistant") {
            prompt += "<|im_start|>assistant\n<think></think>" + contents[i] + "<|im_end|>\n";
        } else {
            prompt += "<|im_start|>" + roles[i] + "\n" + contents[i] + "<|im_end|>\n";
        }
    }
    prompt += "<|im_start|>assistant\n";
    return prompt;
}

// ---------------------------------------------------------------- backend inventory

// The ggml devices found at runtime. The Vulkan backend is a plugin: it only
// shows up here when libggml-vulkan.so was dlopened AND the device was created,
// so this is the only reliable answer to "is there a GPU?".
struct BackendInventory {
    bool has_gpu = false;
    std::string gpu_name;
    std::string gpu_desc;
    int n_cpu = 0;
    std::vector<std::string> devices;
};

BackendInventory inventory() {
    BackendInventory inv;
    const size_t n = ggml_backend_dev_count();
    for (size_t i = 0; i < n; i++) {
        ggml_backend_dev_t dev = ggml_backend_dev_get(i);
        if (!dev) continue;
        const char * name = ggml_backend_dev_name(dev);
        const char * desc = ggml_backend_dev_description(dev);
        const auto type = ggml_backend_dev_type(dev);
        inv.devices.push_back(name ? name : "?");
        switch (type) {
            case GGML_BACKEND_DEVICE_TYPE_GPU:
            case GGML_BACKEND_DEVICE_TYPE_IGPU:
            case GGML_BACKEND_DEVICE_TYPE_ACCEL:
                if (!inv.has_gpu) {
                    inv.has_gpu = true;
                    inv.gpu_name = name ? name : "GPU";
                    inv.gpu_desc = desc ? desc : "";
                }
                break;
            case GGML_BACKEND_DEVICE_TYPE_CPU:
                inv.n_cpu++;
                break;
            default:
                break;
        }
    }
    return inv;
}

// Releases everything loadAttempt() created. The backend registry itself is
// untouched: only the model, the context and the projector are freed.
void releaseModel() {
    if (g_mtmd) { mtmd_free(g_mtmd); g_mtmd = nullptr; }
    if (g_ctx) { llama_free(g_ctx); g_ctx = nullptr; }
    if (g_model) { llama_model_free(g_model); g_model = nullptr; }
    g_vocab = nullptr;
}

// One token through the whole graph: it validates the compute path (Vulkan
// shaders, driver allocations) that a successful model load does NOT prove.
// A driver that fails here is caught before the user talks to the model.
bool probeDecode() {
    if (!g_ctx || !g_vocab) return false;
    std::vector<llama_token> tokens = tokenize(" ", true);
    if (tokens.empty()) return true;
    llama_batch batch = llama_batch_get_one(tokens.data(), 1);
    const int rc = llama_decode(g_ctx, batch);
    clearKV();
    return rc == 0;
}

// ---------------------------------------------------------------- model

// One load attempt: model + context + projector. Everything it creates is
// released on failure, so the caller can try another configuration.
bool loadAttempt(const std::string & model_path, const std::string & mmproj_path,
                 int gpu_layers, std::string & error) {
    llama_model_params model_params = llama_model_default_params();
    model_params.n_gpu_layers = gpu_layers;

    // TEMP DEBUG: AILOCAL_CPU_ONLY=1 forces a true CPU-only context. With a
    // GPU device registered, llama.cpp offloads parts of the graph to the GPU
    // even with n_gpu_layers=0 (measured on PC: 894/1330 prompt nodes on
    // Vulkan at ngl=0), so "gpuLayers=0" does not mean "CPU kernels" unless
    // no GPU device is given to the model at all.
    static ggml_backend_dev_t cpu_only_devices[1] = { nullptr };
    if (const char * cpu_only = getenv("AILOCAL_CPU_ONLY"); cpu_only && *cpu_only && strcmp(cpu_only, "0") != 0) {
        model_params.devices = cpu_only_devices;
        LOGI("omni: AILOCAL_CPU_ONLY set, model devices forced to CPU-only");
    }

    g_model = llama_model_load_from_file(model_path.c_str(), model_params);
    if (g_model == nullptr) {
        error = "llama_model_load_from_file failed: " + model_path;
        return false;
    }

    // Fastest configuration first, safest last. A quantized V cache needs Flash
    // Attention, and some Adreno/Mali drivers or model graphs reject FA: if the
    // context cannot be created we step down instead of leaving the engine dead.
    struct ctx_try { llama_flash_attn_type fa; ggml_type kv; const char * name; };
    std::vector<ctx_try> tries = {
        { LLAMA_FLASH_ATTN_TYPE_ENABLED,  GGML_TYPE_Q8_0, "fa+q8_0" },
        { LLAMA_FLASH_ATTN_TYPE_ENABLED,  GGML_TYPE_F16,  "fa+f16"  },
        { LLAMA_FLASH_ATTN_TYPE_DISABLED, GGML_TYPE_F16,  "f16"     },
        { LLAMA_FLASH_ATTN_TYPE_DISABLED, GGML_TYPE_F32,  "f32"     },
    };
    // AILOCAL_KV_CFG forces a single configuration (fa+q8_0 | fa+f16 | f16 | f32):
    // useful to isolate a broken backend path without rebuilding.
    if (const char * forced = getenv("AILOCAL_KV_CFG"); forced && *forced) {
        std::vector<ctx_try> selected;
        for (const auto & t : tries) {
            if (strcmp(t.name, forced) == 0) selected.push_back(t);
        }
        if (!selected.empty()) tries.swap(selected);
    }

    for (const auto & t : tries) {
        llama_context_params ctx_params = llama_context_default_params();
        ctx_params.n_ctx = g_n_ctx;
        // A big logical batch lets the scheduler split long prompts into 512-token
        // ubatches instead of failing when the history exceeds one batch.
        ctx_params.n_batch = 2048;
        ctx_params.n_ubatch = 512;
        ctx_params.n_threads = g_n_threads;
        ctx_params.n_threads_batch = g_n_threads;
        // The TTS helper reads the backbone hidden state with llama_get_embeddings_ith(): without
        // this flag it returns nullptr and no audio frame can be generated.
        ctx_params.embeddings = true;
        ctx_params.flash_attn_type = t.fa;
        ctx_params.type_k = t.kv;
        ctx_params.type_v = t.kv;

        g_ctx = llama_init_from_model(g_model, ctx_params);
        if (g_ctx != nullptr) {
            g_ctx_cfg = t.name;
            LOGI("omni context: %s, n_ctx=%d, n_batch=%u, n_ubatch=%u, threads=%d",
                 t.name, g_n_ctx, ctx_params.n_batch, ctx_params.n_ubatch, g_n_threads);
            break;
        }
        LOGW("omni context: %s rejected, trying the next one", t.name);
    }
    if (g_ctx == nullptr) {
        error = "llama_init_from_model failed (fa+q8_0, fa+f16, f16)";
        releaseModel();
        return false;
    }

    g_vocab = llama_model_get_vocab(g_model);

    // The model can be loaded on the GPU and still fail on the first real
    // inference (unsupported shader, driver error): probe it here.
    if (!probeDecode()) {
        error = "the compute path failed the first decode";
        releaseModel();
        return false;
    }

    mtmd_context_params mparams = mtmd_context_params_default();
    // The audio projector stays on the CPU: on some drivers (Adreno) the GPU path
    // makes the whole model load fail.
    mparams.use_gpu = false;
    g_mtmd = mtmd_init_from_file(mmproj_path.c_str(), g_model, mparams);
    if (g_mtmd == nullptr) {
        error = "mtmd_init_from_file failed: " + mmproj_path;
        releaseModel();
        return false;
    }

    return true;
}

bool loadNative(const std::string & model_path, const std::string & mmproj_path,
                int gpu_layers, int threads, int ctx_size, const std::string & lib_dir,
                std::string & error) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_loaded) return true;

    g_n_threads = std::min(std::max(threads, 1), 16);
    // TEMP DEBUG: override del numero di thread via env (test threading/barrier ARM).
    if (const char * env_threads = std::getenv("AILOCAL_THREADS")) {
        const int t = atoi(env_threads);
        if (t > 0) {
            g_n_threads = std::min(t, 16);
            LOGI("omni: threads override from env = %d", g_n_threads);
        }
    }
    g_n_ctx = ctx_size > 0 ? ctx_size : 8192;
    g_ngl = 0;
    g_fallback = false;
    g_fallback_reason.clear();

    // Route the llama.cpp/ggml log to logcat FIRST: the backend init below is the
    // noisiest part (Vulkan device enumeration, OpenCL platforms) and would be lost.
    auto log_line = [](ggml_log_level level, const char * text, void *) {
        __android_log_print(ANDROID_LOG_INFO, "llama", "%s", text);
    };
    llama_log_set(log_line, nullptr);
    ggml_log_set(log_line, nullptr);

    // TEMP DEBUG: fingerprint of the model file (raw bytes + ggml dequantization).
    // Enabled with AILOCAL_PROBE=1 in the env file. The report goes to the app
    // internal directory: stdout of an app process is not visible in logcat.
    if (const char * probe = std::getenv("AILOCAL_PROBE")) {
        if (*probe && strcmp(probe, "0") != 0) {
            const char * out = "/data/data/dev.ailocalvoiceserver.android/files/probe.txt";
            FILE * saved = stdout;
            if (freopen(out, "w", stdout)) {
                ailocal_probe_model(model_path.c_str());
                fflush(stdout);
                freopen("/dev/null", "w", stdout);
            }
            (void) saved;
            LOGI("omni: probe written to %s", out);
        }
    }

    // Backends are plugins (GGML_BACKEND_DL=ON): libggml-cpu.so is not linked
    // into libggml.so, it is dlopened here. Pass the app native lib dir because
    // the default search paths do not contain it on Android.
    const std::string dir = lib_dir.empty() ? currentLibDir() : lib_dir;
    if (!dir.empty()) {
        ggml_backend_load_all_from_path(dir.c_str());
    } else {
        ggml_backend_load_all();
    }
    llama_backend_init();

    // TEMP DEBUG: per-node bisect of the real compute graph (sched eval
    // callback). Enabled with AILOCAL_TRACE=1: one compact checksum line per
    // computed node, to be diffed against the PC trace of the same run.
    // Must run after the backends are loaded (with GGML_BACKEND_DL the CPU
    // backend is a plugin resolved from dir).
    if (const char * trace = std::getenv("AILOCAL_TRACE")) {
        if (*trace && strcmp(trace, "0") != 0) {
            const char * out = "/data/data/dev.ailocalvoiceserver.android/files/trace.txt";
            ailocal_trace_model(model_path.c_str(), out, dir.c_str());
            LOGI("omni: trace written to %s", out);
        }
    }

    const BackendInventory inv = inventory();
    g_has_gpu = inv.has_gpu;
    g_gpu_name = inv.gpu_name;
    g_gpu_desc = inv.gpu_desc;
    g_devices.clear();
    for (size_t i = 0; i < inv.devices.size(); i++) {
        if (i) g_devices += ",";
        g_devices += inv.devices[i];
    }
    LOGI("omni devices: %zu (%s) lib_dir=%s", ggml_backend_dev_count(), g_devices.c_str(), dir.c_str());
    if (ggml_backend_dev_count() == 0) {
        error = "no ggml backend found in " + dir;
        return false;
    }

    std::string gpu_error;

    // 1) the requested configuration: the GPU, when it was asked for and exists.
    if (gpu_layers > 0) {
        if (!inv.has_gpu) {
            gpu_error = inv.devices.empty() ? "no backend loaded" : "no GPU backend available";
            LOGW("omni: %s, the model runs on the CPU", gpu_error.c_str());
            g_fallback = true;
            g_fallback_reason = gpu_error;
        } else {
            std::string err;
            if (loadAttempt(model_path, mmproj_path, gpu_layers, err)) {
                g_ngl = gpu_layers;
                g_loaded = true;
                LOGI("omni loaded on %s (%s), ngl=%d, ctx=%d, cfg=%s",
                     g_gpu_name.c_str(), g_gpu_desc.c_str(), g_ngl, g_n_ctx, g_ctx_cfg.c_str());
                return true;
            }
            gpu_error = err;
            LOGW("omni: the GPU attempt failed (%s), falling back to the CPU", err.c_str());
            releaseModel();
            g_fallback = true;
            g_fallback_reason = err;
        }
    }

    // 2) the CPU: always available, it is the safety net of the whole engine.
    std::string cpu_error;
    if (loadAttempt(model_path, mmproj_path, 0, cpu_error)) {
        g_ngl = 0;
        g_loaded = true;
        LOGI("omni loaded on the CPU, ctx=%d, threads=%d, cfg=%s%s%s",
             g_n_ctx, g_n_threads, g_ctx_cfg.c_str(),
             g_fallback ? ", fallback from the GPU: " : "", g_fallback ? g_fallback_reason.c_str() : "");
        return true;
    }

    error = cpu_error;
    LOGE("omni: the CPU load failed too: %s", cpu_error.c_str());
    return false;
}

void freeNative() {
    std::lock_guard<std::mutex> lock(g_mutex);
    releaseModel();
    g_loaded = false;
    llama_backend_free();
}

// ---------------------------------------------------------------- sampling

std::string generate(int max_tokens, float temperature) {
    auto start = std::chrono::steady_clock::now();
    std::string out;
    int tokens = 0;

    // Same chain as llama-server and the desktop: penalties -> top-k -> top-p ->
    // temp -> pick. Without top-k/top-p the token is drawn from the whole
    // vocabulary (128k) and the answer is garbage.
    llama_sampler * sampler = llama_sampler_chain_init(llama_sampler_chain_default_params());
    llama_sampler_chain_add(sampler, llama_sampler_init_penalties(
        llama_vocab_n_tokens(g_vocab), 64, 1.1f, 0.0f, 0.0f));
    llama_sampler_chain_add(sampler, llama_sampler_init_top_k(40));
    llama_sampler_chain_add(sampler, llama_sampler_init_top_p(0.9f, 1));
    if (temperature > 0.0f) {
        llama_sampler_chain_add(sampler, llama_sampler_init_temp(temperature));
        llama_sampler_chain_add(sampler, llama_sampler_init_dist(LLAMA_DEFAULT_SEED));
    } else {
        llama_sampler_chain_add(sampler, llama_sampler_init_greedy());
    }

    for (int i = 0; i < max_tokens; i++) {
        llama_token id = llama_sampler_sample(sampler, g_ctx, -1);
        if (id == llama_vocab_eos(g_vocab)) break;
        char piece[64];
        int32_t n = llama_token_to_piece(g_vocab, id, piece, (int32_t) sizeof(piece), 0, false);
        if (n < 0) {
            // The token is longer than the buffer: retry with the size it asks for.
            std::vector<char> big((size_t) -n);
            n = llama_token_to_piece(g_vocab, id, big.data(), (int32_t) big.size(), 0, false);
            if (n > 0) out.append(big.data(), n);
        } else if (n > 0) {
            out.append(piece, n);
        }

        llama_batch batch = llama_batch_get_one(&id, 1);
        if (llama_decode(g_ctx, batch) != 0) break;
        tokens++;
    }

    llama_sampler_free(sampler);
    g_last_tokens = tokens;
    g_last_ms = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - start).count();
    return out;
}

} // namespace

// ---------------------------------------------------------------- JNI

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeLoad(JNIEnv * env, jobject, jstring jModel,
                                                      jstring jMmproj, jint gpuLayers, jint threads,
                                                      jint contextSize, jstring jLibDir) {
    std::string model = jstringToStd(env, jModel);
    std::string mmproj = jstringToStd(env, jMmproj);
    std::string lib_dir = jstringToStd(env, jLibDir);
    std::string error;
    bool ok = loadNative(model, mmproj, gpuLayers, threads, contextSize, lib_dir, error);
    return stdToJstring(env, ok ? "ok" : error);
}

extern "C" JNIEXPORT void JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeFree(JNIEnv *, jobject) {
    freeNative();
}

// The real backend state, as the native core sees it: the UI must show what is
// running, not what was requested. Fields are separated by ';' and the values
// never contain it.
extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeBackendInfo(JNIEnv * env, jobject) {
    std::lock_guard<std::mutex> lock(g_mutex);
    std::string out;
    out += "gpu=";         out += g_has_gpu ? "1" : "0";
    out += ";gpu_name=";   out += g_gpu_name;
    out += ";gpu_desc=";   out += g_gpu_desc;
    out += ";ngl=";        out += std::to_string(g_ngl);
    out += ";ctx=";        out += std::to_string(g_n_ctx);
    out += ";threads=";    out += std::to_string(g_n_threads);
    out += ";cfg=";        out += g_ctx_cfg;
    out += ";fallback=";   out += g_fallback ? "1" : "0";
    out += ";reason=";     out += g_fallback_reason;
    out += ";devices=";    out += g_devices;
    return stdToJstring(env, out);
}

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeVoices(JNIEnv * env, jobject) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_mtmd) return stdToJstring(env, "");
    std::string out;
    mtmd_gen_audio_info info = mtmd_gen_audio_get_info(g_mtmd);
    for (int32_t i = 0; i < info.n_voices; i++) {
        const char * name = mtmd_gen_audio_voice_name(g_mtmd, i);
        if (!name) continue;
        if (!out.empty()) out += ",";
        out += name;
    }
    return stdToJstring(env, out);
}

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeLastStats(JNIEnv * env, jobject) {
    return stdToJstring(env, std::to_string(g_last_tokens) + "," + std::to_string(g_last_ms) +
                              "," + std::to_string(g_last_prompt_tokens));
}

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeChat(JNIEnv * env, jobject, jstring jMessages,
                                                      jint maxTokens, jfloat temperature) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_loaded) return stdToJstring(env, "The omni model is not loaded");

    std::string payload = jstringToStd(env, jMessages);
    std::vector<std::string> roles;
    std::vector<std::string> contents;
    std::string system;
    bool hasSystem = false;

    size_t start = 0;
    while (start < payload.size()) {
        size_t end = payload.find('\n', start);
        if (end == std::string::npos) end = payload.size();
        std::string line = payload.substr(start, end - start);
        size_t tab = line.find('\t');
        if (tab != std::string::npos) {
            std::string role = line.substr(0, tab);
            std::string content = line.substr(tab + 1);
            if (role == "system") { system = content; hasSystem = true; }
            else { roles.push_back(role); contents.push_back(content); }
        }
        start = end + 1;
    }

    std::string prompt;

    // The model's own Jinja template (the same one used by llama-server and the desktop):
        // a hand-built ChatML is subtly different and makes the model answer the system prompt.
    auto tmpls = common_chat_templates_init(g_model, "");
    common_chat_templates_inputs inputs;
    if (!system.empty() || hasSystem) inputs.messages.push_back({"system", system});
    for (size_t i = 0; i < roles.size(); i++) inputs.messages.push_back({roles[i], contents[i]});
    inputs.add_generation_prompt = true;
    inputs.use_jinja = true;
    inputs.enable_thinking = false;
    inputs.add_bos = true;
    try {
        prompt = common_chat_templates_apply(tmpls.get(), inputs).prompt.str();
    } catch (const std::exception & e) {
        LOGE("omni chat: template failed: %s", e.what());
    }
    if (prompt.empty()) prompt = buildChatPrompt(hasSystem ? system : std::string(), roles, contents);

    LOGI("omni chat prompt: %s", prompt.substr(0, 400).c_str());

    clearKV();
    std::vector<llama_token> tokens = tokenize(prompt, true);
    g_last_prompt_tokens = (int64_t) tokens.size();
    if (!decodeAll(tokens)) return stdToJstring(env, "llama_decode failed");
    // Diagnostic dump (embeddings + top-5 logits): only when AILOCAL_DBG=1.
    if (const char * dbg = std::getenv("AILOCAL_DBG"); dbg && *dbg && strcmp(dbg, "0") != 0) {
        dumpDebug(tokens);
    }

    return stdToJstring(env, generate(maxTokens > 0 ? maxTokens : 256, temperature));
}

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeTranscribe(JNIEnv * env, jobject,
                                                            jstring jPcm, jstring jLanguage) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_loaded || !g_mtmd) return stdToJstring(env, "The omni model is not loaded");

    std::string lang = jLanguage ? jstringToStd(env, jLanguage) : "";
    // The ASR prompt of the model card: the instruction is the system message, the audio is the user turn.
    std::string prompt =
        "<|im_start|>system\nPerform ASR in " + languageName(lang) + ".<|im_end|>\n"
        "<|im_start|>user\n<__media__><|im_end|>\n"
        "<|im_start|>assistant\n";

    std::vector<uint8_t> bytes = b64decode(jstringToStd(env, jPcm));
    size_t n = bytes.size() / 2;
    if (n == 0) return stdToJstring(env, "");

    std::vector<float> samples(n);
    for (size_t i = 0; i < n; i++) {
        int16_t s = (int16_t)((uint16_t)bytes[2 * i] | ((uint16_t)bytes[2 * i + 1] << 8));
        samples[i] = s / 32768.0f;
    }

    mtmd_bitmap * audio = mtmd_bitmap_init_from_audio(n, samples.data());
    if (!audio) return stdToJstring(env, "cannot build the audio bitmap");

    mtmd_input_text text = { prompt.c_str(), prompt.size(), true, true };
    const mtmd_bitmap * bitmaps[] = { audio };
    mtmd_input_chunks * chunks = mtmd_input_chunks_init();
    int rc = mtmd_tokenize(g_mtmd, chunks, &text, bitmaps, 1);
    if (rc != 0) {
        mtmd_input_chunks_free(chunks);
        mtmd_bitmap_free(audio);
        return stdToJstring(env, "tokenize failed");
    }

    clearKV();
    llama_pos n_past = 0;
    rc = mtmd_helper_eval_chunks(g_mtmd, g_ctx, chunks, n_past, 0, 512, true, &n_past);
    mtmd_input_chunks_free(chunks);
    mtmd_bitmap_free(audio);

    if (rc != 0) {
        LOGE("omni asr: eval chunks rc=%d", rc);
        return stdToJstring(env, "decode failed");
    }

    std::string out = generate(256, 0.0f);
    LOGI("omni asr: %zu chars: %s", out.size(), out.substr(0, 200).c_str());
    return stdToJstring(env, out);
}

extern "C" JNIEXPORT jstring JNICALL
Java_dev_ailocalvoiceserver_android_LlamaEngine_nativeSpeak(JNIEnv * env, jobject, jstring jText,
                                                       jstring jVoice, jstring jLang) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_loaded || !g_mtmd) return stdToJstring(env, "The omni model is not loaded");

    std::string text = jstringToStd(env, jText);
    std::string voice = jVoice ? jstringToStd(env, jVoice) : "female";
    if (voice != "male") voice = "female";
    std::string lang = jLang ? jstringToStd(env, jLang) : "it";
    if (lang.empty()) lang = "it";

    // The "tts" chat template (the same one used by llama-tts).
    auto tmpls = common_chat_templates_init(g_model, "");
    std::string prompt = common_chat_get_tts_prompt(
        tmpls.get(), text, lang, voice,
        [&](const std::string & word) -> std::string {
            char buf[512];
            return mtmd_gen_audio_g2p(g_mtmd, word.c_str(), buf, sizeof(buf)) > 0 ? std::string(buf) : std::string();
        });
    if (prompt.empty()) prompt = text;

    mtmd_bitmap * speaker = mtmd_gen_audio_get_voice(g_mtmd, voice.c_str());
    if (!speaker) return stdToJstring(env, "unknown voice");
    std::unique_ptr<mtmd_bitmap, decltype(&mtmd_bitmap_free)> speaker_guard(speaker, mtmd_bitmap_free);

    mtmd_helper_gen_audio * gen = mtmd_helper_gen_audio_init(g_ctx, g_mtmd);
    if (!gen) return stdToJstring(env, "audio generation not supported");
    std::unique_ptr<mtmd_helper_gen_audio, decltype(&mtmd_helper_gen_audio_free)> gen_guard(gen, mtmd_helper_gen_audio_free);

    mtmd_helper_gen_audio_inp inp = mtmd_helper_gen_audio_inp_default();
    inp.seq_id = 0;
    inp.prompt = prompt.c_str();
    inp.prompt_len = prompt.size();
    inp.speaker_ref = speaker;
    inp.lang = lang.c_str();
    inp.top_k = 40;
    inp.top_p = 0.95f;
    inp.seed = 42;
    inp.temp = 0.4f;

    try {
        // A new utterance: the cache of the previous chat must not leak into the TTS prompt.
        clearKV();
        if (mtmd_helper_gen_audio_set_input(gen, &inp) != 0)
            return stdToJstring(env, "set_input failed");

        for (;;) {
            int32_t ret = mtmd_helper_gen_audio_step_prompt(gen, 512);
            if (ret < 0) return stdToJstring(env, "prompt processing failed");
            if (ret == 0) break;
        }

        // No clearKV() here: the prompt was just evaluated, the cache is its context.

        llama_sampler * sampler = llama_sampler_chain_init(llama_sampler_chain_default_params());
        llama_sampler_chain_add(sampler, llama_sampler_init_temp(0.4f));
        llama_sampler_chain_add(sampler, llama_sampler_init_dist(42));

        auto sample = [&]() -> llama_token {
            return llama_sampler_sample(sampler, g_ctx, -1);
        };

        const int max_frames = mtmd_helper_gen_audio_max_frames(gen);
        llama_token sampled = sample();
        const float * h_state = llama_get_embeddings_ith(g_ctx, -1);
        LOGI("omni tts: max_frames=%d sampled=%d embd=%p", max_frames, (int) sampled, (const void *) h_state);
        bool stop = false;
        int frames = 0;
        while (!stop && frames < max_frames) {
            const float * h_next = nullptr;
            int32_t rc = mtmd_helper_gen_audio_step_gen(gen, sampled, h_state, &h_next, &stop);
            if (rc != 0) { LOGE("omni tts: step_gen rc=%d at frame %d", rc, frames); break; }
            if (!h_next) { LOGI("omni tts: step_gen returned no state at frame %d", frames); break; }
            frames++;
            h_state = h_next;
            sampled = sample();
        }
        llama_sampler_free(sampler);

        int32_t out_rate = 0;
        const char * data = nullptr;
        size_t len = 0;
        int64_t n_samples = 0;
        if (mtmd_helper_gen_audio_get_output(gen, &out_rate, &data, &len, &n_samples) != 0 || len == 0)
            return stdToJstring(env, "no audio generated");

        LOGI("omni tts: %d frames, %zu bytes, %d Hz", frames, len, out_rate);
        return stdToJstring(env, b64encode((const uint8_t *)data, len));
    } catch (const std::exception & e) {
        LOGE("omni tts failed: %s", e.what());
        return stdToJstring(env, "tts failed");
    }
}