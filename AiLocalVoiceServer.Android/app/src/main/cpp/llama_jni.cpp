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
#include <cstring>
#include <dlfcn.h>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "llama.h"
#include "mtmd.h"
#include "mtmd-helper.h"
#include "ggml.h"
#include "ggml-backend.h"
#include "common/chat.h"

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
int g_n_ctx = 16384;
bool g_loaded = false;

// Which context configuration survived the fallback chain ("fa+q8_0", "fa+f16", "f16").
std::string g_ctx_cfg;

// Statistics of the last chat turn (tokens generated and wall time).
int64_t g_last_tokens = 0;
int64_t g_last_ms = 0;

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

jstring stdToJstring(JNIEnv * env, const std::string & value) {
    return env->NewStringUTF(value.c_str());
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

// ---------------------------------------------------------------- model

bool loadNative(const std::string & model_path, const std::string & mmproj_path,
                int gpu_layers, int threads, int ctx_size, const std::string & lib_dir,
                std::string & error) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_loaded) return true;

    g_n_threads = threads > 0 ? threads : 4;
    g_n_ctx = ctx_size > 0 ? ctx_size : 16384;

    // Route the llama.cpp/ggml log to logcat FIRST: the backend init below is the
    // noisiest part (Vulkan device enumeration, OpenCL platforms) and would be lost.
    auto log_line = [](ggml_log_level level, const char * text, void *) {
        __android_log_print(ANDROID_LOG_INFO, "llama", "%s", text);
    };
    llama_log_set(log_line, nullptr);
    ggml_log_set(log_line, nullptr);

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
    LOGI("omni devices: %zu (lib_dir=%s)", ggml_backend_dev_count(), dir.c_str());
    if (ggml_backend_dev_count() == 0) {
        error = "no ggml backend found in " + dir;
        return false;
    }

    llama_model_params model_params = llama_model_default_params();
    model_params.n_gpu_layers = gpu_layers;

    g_model = llama_model_load_from_file(model_path.c_str(), model_params);
    if (g_model == nullptr) {
        error = "llama_model_load_from_file failed: " + model_path;
        return false;
    }

    // Fastest configuration first, safest last. A quantized V cache needs Flash
    // Attention, and some Adreno/Mali drivers or model graphs reject FA: if the
    // context cannot be created we step down instead of leaving the engine dead.
    struct ctx_try { llama_flash_attn_type fa; ggml_type kv; const char * name; };
    const ctx_try tries[] = {
        { LLAMA_FLASH_ATTN_TYPE_ENABLED,  GGML_TYPE_Q8_0, "fa+q8_0" },
        { LLAMA_FLASH_ATTN_TYPE_ENABLED,  GGML_TYPE_F16,  "fa+f16"  },
        { LLAMA_FLASH_ATTN_TYPE_DISABLED, GGML_TYPE_F16,  "f16"     },
    };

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
        return false;
    }

    g_vocab = llama_model_get_vocab(g_model);

    mtmd_context_params mparams = mtmd_context_params_default();
    // The audio projector stays on the CPU: on some drivers (Adreno) the GPU path
    // makes the whole model load fail.
    mparams.use_gpu = false;
    g_mtmd = mtmd_init_from_file(mmproj_path.c_str(), g_model, mparams);
    if (g_mtmd == nullptr) {
        error = "mtmd_init_from_file failed: " + mmproj_path;
        return false;
    }

    g_loaded = true;
    LOGI("omni loaded: %s (+ %s), ctx=%d, threads=%d, ngl=%d, cfg=%s",
         model_path.c_str(), mmproj_path.c_str(), g_n_ctx, g_n_threads, gpu_layers,
         g_ctx_cfg.c_str());
    return true;
}

void freeNative() {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_mtmd) { mtmd_free(g_mtmd); g_mtmd = nullptr; }
    if (g_ctx) { llama_free(g_ctx); g_ctx = nullptr; }
    if (g_model) { llama_model_free(g_model); g_model = nullptr; }
    g_vocab = nullptr;
    g_loaded = false;
    llama_backend_free();
}

// ---------------------------------------------------------------- sampling

std::string generate(int max_tokens, float temperature) {
    auto start = std::chrono::steady_clock::now();
    std::string out;
    int tokens = 0;
    llama_sampler * sampler = llama_sampler_chain_init(llama_sampler_chain_default_params());
    if (temperature > 0.0f) llama_sampler_chain_add(sampler, llama_sampler_init_temp(temperature));
    llama_sampler_chain_add(sampler, llama_sampler_init_dist(0));

    for (int i = 0; i < max_tokens; i++) {
        llama_token id = llama_sampler_sample(sampler, g_ctx, -1);
        if (id == llama_vocab_eos(g_vocab)) break;
        char piece[8];
        int32_t n = llama_token_to_piece(g_vocab, id, piece, (int32_t) sizeof(piece), 0, false);
        if (n > 0) out.append(piece, n);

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
    return stdToJstring(env, std::to_string(g_last_tokens) + "," + std::to_string(g_last_ms));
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
    if (!decodeAll(tokens)) return stdToJstring(env, "llama_decode failed");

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