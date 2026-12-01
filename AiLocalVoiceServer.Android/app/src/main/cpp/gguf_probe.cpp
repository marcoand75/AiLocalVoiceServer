#include "gguf_probe.h"

#include "ggml.h"
#include "ggml-alloc.h"
#include "ggml-backend.h"
#include "ggml-cpu.h"
#include "gguf.h"
#include "llama.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <utility>
#include <vector>

#if defined(__unix__) || defined(__APPLE__)
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>
#endif



static uint64_t fnv1a(const void * data, size_t n) {
    const uint8_t * p = (const uint8_t *) data;
    uint64_t h = 1469598103934665603ULL;
    for (size_t i = 0; i < n; i++) {
        h ^= p[i];
        h *= 1099511628211ULL;
    }
    return h;
}

// Checksum tolerant to float rounding: values are snapped to 1e-4 before
// hashing, so a kernel that differs only by accumulation order (1e-6) still
// matches while a structurally different result does not.
static uint64_t fnv1a_round(const float * v, size_t n) {
    uint64_t h = 1469598103934665603ULL;
    for (size_t i = 0; i < n; i++) {
        int64_t q = (int64_t) (v[i] * 10000.0f + (v[i] < 0 ? -0.5f : 0.5f));
        uint8_t b[8];
        for (int k = 0; k < 8; k++) b[k] = (uint8_t) ((uint64_t) q >> (8 * k));
        h = fnv1a(b, 8) ^ h;
        h *= 1099511628211ULL;
    }
    return h;
}

// Integer-only PRNG: the generated floats are exactly representable in
// binary32 and do not depend on the platform libm, so PC and Android must
// produce byte-identical test vectors.
static uint32_t g_rng = 0x12345678u;
static float det_float() {
    g_rng = g_rng * 1664525u + 1013904223u;
    const int32_t v = (int32_t)(g_rng >> 8) - (int32_t)(1 << 23);
    return (float) v / 8388608.0f; // exact: |v| < 2^23
}

static const size_t PROBE_PREFIX = 65536; // bytes read per tensor

struct probe_ctx {
    struct gguf_context * gguf = nullptr;
    FILE * f = nullptr;
    size_t data_off = 0;
    std::vector<uint8_t> raw;
};

// ---------------------------------------------------------------------------
// Quantized matmul on the CPU backend: the code path that runs on device
// (NEON) and on PC (SSE/AVX). Same inputs => same output, or the SIMD
// kernels disagree.
// ---------------------------------------------------------------------------
static void probe_mul_mat(const char * tag,
                           enum ggml_type type,
                           int64_t K, int64_t N,
                           const void * qa, size_t qa_size,
                           const float * x, size_t n_x) {
    const size_t mem = 256 * 1024 * 1024;
    // no_alloc = true: the tensors are allocated later on the backend buffer
    // (ggml_backend_alloc_ctx_tensors requires it).
    struct ggml_init_params ip = { mem, NULL, true };
    struct ggml_context * ctx = ggml_init(ip);
    if (!ctx) {
        printf("[probe] %s: ggml_init failed\n", tag);
        return;
    }

    // src1 stays F32: ggml quantizes it to the vec-dot type internally,
    // exactly like the real graph does.
    struct ggml_tensor * a = ggml_new_tensor_2d(ctx, type, K, N);
    struct ggml_tensor * b = ggml_new_tensor_2d(ctx, GGML_TYPE_F32, K, 1);
    struct ggml_tensor * c = ggml_mul_mat(ctx, a, b);

    ggml_backend_t backend = ggml_backend_cpu_init();
    ggml_backend_buffer_t buf = ggml_backend_alloc_ctx_tensors(ctx, backend);
    if (!buf || !backend) {
        printf("[probe] %s: backend alloc failed\n", tag);
        ggml_free(ctx);
        return;
    }

    memcpy(a->data, qa, qa_size);
    memcpy(b->data, x, n_x * sizeof(float));

    struct ggml_cgraph * gf = ggml_new_graph(ctx);
    ggml_build_forward_expand(gf, c);
    const ggml_status st = ggml_backend_graph_compute(backend, gf);

    const float * out = (const float *) c->data;
    printf("[probe] %s status=%d exact=%016llx rounded=%016llx first8:", tag, (int) st,
           (unsigned long long) fnv1a(out, (size_t) N * sizeof(float)),
           (unsigned long long) fnv1a_round(out, (size_t) N));
    for (int i = 0; i < 8 && i < (int) N; i++) printf(" %.6f", out[i]);
    printf("\n");
    fflush(stdout);

    ggml_backend_buffer_free(buf);
    ggml_backend_free(backend);
    ggml_free(ctx);
}

// get_rows on a quantized tensor: the embedding lookup path.
static void probe_get_rows(const char * tag,
                           enum ggml_type type,
                           int64_t K, int64_t N,
                           const void * qa, size_t qa_size,
                           const int32_t * ids, int n_ids) {
    const size_t mem = 256 * 1024 * 1024;
    struct ggml_init_params ip = { mem, NULL, true };
    struct ggml_context * ctx = ggml_init(ip);
    if (!ctx) {
        printf("[probe] %s: ggml_init failed\n", tag);
        return;
    }

    struct ggml_tensor * a = ggml_new_tensor_2d(ctx, type, K, N);
    struct ggml_tensor * ids_t = ggml_new_tensor_1d(ctx, GGML_TYPE_I32, n_ids);
    struct ggml_tensor * c = ggml_get_rows(ctx, a, ids_t);

    ggml_backend_t backend = ggml_backend_cpu_init();
    ggml_backend_buffer_t buf = ggml_backend_alloc_ctx_tensors(ctx, backend);
    if (!buf || !backend) {
        printf("[probe] %s: backend alloc failed\n", tag);
        ggml_free(ctx);
        return;
    }

    memcpy(a->data, qa, qa_size);
    memcpy(ids_t->data, ids, (size_t) n_ids * sizeof(int32_t));

    struct ggml_cgraph * gf = ggml_new_graph(ctx);
    ggml_build_forward_expand(gf, c);
    const ggml_status st = ggml_backend_graph_compute(backend, gf);

    const float * out = (const float *) c->data;
    const size_t n = (size_t) n_ids * (size_t) K;
    printf("[probe] %s status=%d exact=%016llx rounded=%016llx first8:", tag, (int) st,
           (unsigned long long) fnv1a(out, n * sizeof(float)),
           (unsigned long long) fnv1a_round(out, n));
    for (int i = 0; i < 8 && i < (int) n; i++) printf(" %.6f", out[i]);
    printf("\n");
    fflush(stdout);

    ggml_backend_buffer_free(buf);
    ggml_backend_free(backend);
    ggml_free(ctx);
}

static void probe_raw_file(const char * path, probe_ctx & pc) {
    printf("[probe] model=%s\n", path);

    struct gguf_init_params params = { false, nullptr }; // no_alloc: metadata only
    pc.gguf = gguf_init_from_file(path, params);
    if (!pc.gguf) {
        printf("[probe] gguf_init failed\n");
        fflush(stdout);
        return;
    }

    const int nt = gguf_get_n_tensors(pc.gguf);
    pc.data_off = gguf_get_data_offset(pc.gguf);
    printf("[probe] n_tensors=%d n_kv=%d data_offset=%zu alignment=%zu\n",
           nt, gguf_get_n_kv(pc.gguf), pc.data_off, gguf_get_alignment(pc.gguf));

    pc.f = fopen(path, "rb");
    if (!pc.f) {
        printf("[probe] fopen failed\n");
        fflush(stdout);
        return;
    }

    uint64_t all = 1469598103934665603ULL;
    uint64_t all_mmap = 1469598103934665603ULL;
    bool   have_mmap = false;
    const uint8_t * mapped = nullptr;
    size_t mapped_size = 0;

#if defined(__unix__) || defined(__APPLE__)
    {
        const int fd = open(path, O_RDONLY);
        if (fd >= 0) {
            struct stat st;
            if (fstat(fd, &st) == 0 && st.st_size > 0) {
                void * p = mmap(nullptr, (size_t) st.st_size, PROT_READ, MAP_SHARED, fd, 0);
                if (p != MAP_FAILED) {
                    mapped = (const uint8_t *) p;
                    mapped_size = (size_t) st.st_size;
                    have_mmap = true;
                }
            }
            close(fd);
        }
    }
#endif

    for (int i = 0; i < nt; i++) {
        const size_t off = pc.data_off + gguf_get_tensor_offset(pc.gguf, i);
        const size_t sz  = gguf_get_tensor_size(pc.gguf, i);
        const size_t rd  = sz < PROBE_PREFIX ? sz : PROBE_PREFIX;

        pc.raw.resize(rd);
        fseek(pc.f, (long) off, SEEK_SET);
        const size_t got = fread(pc.raw.data(), 1, rd, pc.f);
        const uint64_t h = fnv1a(pc.raw.data(), got);
        all ^= h;
        all *= 1099511628211ULL;

        if (have_mmap && off + rd <= mapped_size) {
            const uint64_t hm = fnv1a(mapped + off, rd);
            all_mmap ^= hm;
            all_mmap *= 1099511628211ULL;
            if (i < 4) {
                printf("[probe] T[%d] %-44s type=%2d size=%9zu raw_fnv=%016llx mmap_fnv=%016llx %s\n",
                       i, gguf_get_tensor_name(pc.gguf, i), (int) gguf_get_tensor_type(pc.gguf, i), sz,
                       (unsigned long long) h, (unsigned long long) hm,
                       h == hm ? "" : "<< MISMATCH");
            }
        } else if (i < 4) {
            printf("[probe] T[%d] %-44s type=%2d size=%9zu raw_fnv=%016llx (no mmap)\n",
                   i, gguf_get_tensor_name(pc.gguf, i), (int) gguf_get_tensor_type(pc.gguf, i), sz,
                   (unsigned long long) h);
        }
    }
    printf("[probe] ALL_RAW_FNV=%016llx\n", (unsigned long long) all);
    if (have_mmap) {
        printf("[probe] ALL_MMAP_FNV=%016llx %s\n", (unsigned long long) all_mmap,
               all == all_mmap ? "(mmap == read)" : "<< MISMATCH");
    }

    // type histogram
    {
        int hist[GGML_TYPE_COUNT] = { 0 };
        for (int i = 0; i < nt; i++) hist[(int) gguf_get_tensor_type(pc.gguf, i)]++;
        for (int t = 0; t < GGML_TYPE_COUNT; t++) {
            if (hist[t]) printf("[probe] type_hist %d (%s) x%d\n", t, ggml_type_name((enum ggml_type) t), hist[t]);
        }
    }
}

static bool read_tensor(probe_ctx & pc, int i, std::vector<uint8_t> & out) {
    const size_t off = pc.data_off + gguf_get_tensor_offset(pc.gguf, i);
    const size_t sz  = gguf_get_tensor_size(pc.gguf, i);
    out.resize(sz);
    fseek(pc.f, (long) off, SEEK_SET);
    return fread(out.data(), 1, sz, pc.f) == sz;
}

void ailocal_probe_model(const char * path) {
    probe_ctx pc;
    probe_raw_file(path, pc);
    if (!pc.gguf || !pc.f) return;

    const int nt = gguf_get_n_tensors(pc.gguf);

    // ---- ggml scalar dequantization of one tensor per quantized type
    {
        static const enum ggml_type types[] = {
            GGML_TYPE_Q4_0, GGML_TYPE_Q4_K, GGML_TYPE_Q5_K, GGML_TYPE_Q6_K, GGML_TYPE_Q8_0,
        };
        for (size_t ti = 0; ti < sizeof(types) / sizeof(types[0]); ti++) {
            for (int i = 0; i < nt; i++) {
                const enum ggml_type type = gguf_get_tensor_type(pc.gguf, i);
                if (type != types[ti]) continue;
                const size_t off = pc.data_off + gguf_get_tensor_offset(pc.gguf, i);
                const size_t sz  = gguf_get_tensor_size(pc.gguf, i);
                const size_t blck = (size_t) ggml_blck_size(type);
                const size_t rd  = ((sz < PROBE_PREFIX ? sz : PROBE_PREFIX) / blck) * blck;
                if (rd == 0) continue;

                pc.raw.resize(rd);
                fseek(pc.f, (long) off, SEEK_SET);
                const size_t got = fread(pc.raw.data(), 1, rd, pc.f);
                const int64_t nelem = (int64_t)(got / blck) * (int64_t) ggml_blck_size(type) / (int64_t) ggml_type_size(type);

                const ggml_type_traits * tt = ggml_get_type_traits(type);
                std::vector<float> out((size_t) nelem);
                tt->to_float(pc.raw.data(), out.data(), nelem);
                printf("[probe] DEQ %-40s type=%d nelem=%lld fnv=%016llx rounded=%016llx first8:",
                       gguf_get_tensor_name(pc.gguf, i), (int) type, (long long) nelem,
                       (unsigned long long) fnv1a(out.data(), out.size() * sizeof(float)),
                       (unsigned long long) fnv1a_round(out.data(), out.size()));
                for (int k = 0; k < 8 && k < (int) nelem; k++) printf(" %.6f", out[(size_t) k]);
                printf("\n");
                break;
            }
        }
    }

    // ---- ggml Q8_1 quantization of a deterministic vector (activation path)
    {
        const int64_t n = 1024;
        std::vector<float> x((size_t) n);
        for (int64_t i = 0; i < n; i++) x[(size_t) i] = det_float();
        const ggml_type_traits * tt = ggml_get_type_traits(GGML_TYPE_Q8_1);
        if (tt && tt->from_float_ref) {
            std::vector<uint8_t> q(ggml_row_size(GGML_TYPE_Q8_1, n));
            tt->from_float_ref(x.data(), q.data(), n);
            printf("[probe] Q8_1 fnv=%016llx first8:", (unsigned long long) fnv1a(q.data(), q.size()));
            for (int k = 0; k < 8; k++) printf(" %02x", q[(size_t) k]);
            printf("\n");
        } else {
            printf("[probe] Q8_1 from_float_ref missing\n");
        }
    }

    // ---- synthetic quantized matmul per weight type (CPU backend, SIMD path)
    {
        static const enum ggml_type types[] = {
            GGML_TYPE_Q4_0, GGML_TYPE_Q4_K, GGML_TYPE_Q5_K, GGML_TYPE_Q6_K,
        };
        for (size_t ti = 0; ti < sizeof(types) / sizeof(types[0]); ti++) {
            const enum ggml_type type = types[ti];
            const ggml_type_traits * tt = ggml_get_type_traits(type);
            if (!tt || !tt->from_float_ref) {
                printf("[probe] type %d: no from_float_ref\n", (int) type);
                continue;
            }
            const int64_t K = 256, N = 64;
            std::vector<float> src((size_t)(K * N));
            for (size_t i = 0; i < src.size(); i++) src[i] = det_float();

            const size_t row_w = ggml_row_size(type, K);
            std::vector<uint8_t> qw(row_w * (size_t) N);
            for (int64_t r = 0; r < N; r++) {
                tt->from_float_ref(src.data() + r * K, qw.data() + r * row_w, K);
            }

            char tag[128];
            snprintf(tag, sizeof(tag), "MULMAT_SYNTH_%s_x_F32", ggml_type_name(type));
            probe_mul_mat(tag, type, K, N, qw.data(), qw.size(), src.data(), (size_t) K);
        }
    }

    // ---- real weight tensor of each quantized type through the same matmul
    {
        static const enum ggml_type types[] = {
            GGML_TYPE_Q4_0, GGML_TYPE_Q4_K, GGML_TYPE_Q5_K, GGML_TYPE_Q6_K,
        };
        for (size_t ti = 0; ti < sizeof(types) / sizeof(types[0]); ti++) {
            const enum ggml_type type = types[ti];
            for (int i = 0; i < nt; i++) {
                if (gguf_get_tensor_type(pc.gguf, i) != type) continue;
                const char * name = gguf_get_tensor_name(pc.gguf, i);
                if (strncmp(name, "blk.0.", 6) != 0) continue;
                const int64_t * ne = gguf_get_tensor_ne(pc.gguf, i);
                const size_t sz = gguf_get_tensor_size(pc.gguf, i);
                if (!ne || ne[0] <= 0 || ne[1] <= 0 || sz > (32u << 20)) continue;
                if (ggml_blck_size(type) && (size_t) ne[0] % ggml_blck_size(type) != 0) continue;

                std::vector<uint8_t> w;
                if (!read_tensor(pc, i, w)) continue;

                const int64_t K = ne[0], N = ne[1];
                std::vector<float> x((size_t) K);
                for (int64_t k = 0; k < K; k++) x[(size_t) k] = det_float();

                char tag[256];
                snprintf(tag, sizeof(tag), "MULMAT_REAL %s K=%lld N=%lld", name, (long long) K, (long long) N);
                probe_mul_mat(tag, type, K, N, w.data(), w.size(), x.data(), (size_t) K);
                break;
            }
        }
    }

    // ---- get_rows (embedding lookup) on a real quantized tensor
    {
        for (int i = 0; i < nt; i++) {
            const enum ggml_type type = gguf_get_tensor_type(pc.gguf, i);
            if (type != GGML_TYPE_Q4_K && type != GGML_TYPE_Q6_K && type != GGML_TYPE_Q4_0) continue;
            const char * name = gguf_get_tensor_name(pc.gguf, i);
            if (strcmp(name, "token_embd.weight") != 0) continue;
            const int64_t * ne = gguf_get_tensor_ne(pc.gguf, i);
            const size_t sz = gguf_get_tensor_size(pc.gguf, i);
            if (!ne || ne[0] <= 0 || ne[1] <= 0) continue;

            // take the first rows only: the full tensor is >200 MB
            const int64_t rows = 16;
            const size_t row_w = ggml_row_size(type, ne[0]);
            std::vector<uint8_t> w(row_w * (size_t) rows);
            const size_t off = pc.data_off + gguf_get_tensor_offset(pc.gguf, i);
            fseek(pc.f, (long) off, SEEK_SET);
            if (fread(w.data(), 1, w.size(), pc.f) != w.size()) continue;

            int32_t ids[8];
            for (int k = 0; k < 8; k++) ids[k] = (int32_t) (k * 2);
            char tag[128];
            snprintf(tag, sizeof(tag), "GET_ROWS %s K=%lld", name, (long long) ne[0]);
            probe_get_rows(tag, type, ne[0], rows, w.data(), w.size(), ids, 8);
            (void) sz;
            break;
        }
    }

    fclose(pc.f);
    fflush(stdout);
}

// ---------------------------------------------------------------------------
// Per-node bisect of the real compute graph.
//
// Runs one model decode with the backend scheduler eval callback and writes
// one compact line per computed node: op, name, shape, byte-exact checksum
// and a rounding-tolerant checksum (floats snapped to 1e-4). PC and device
// must agree line by line; the first line whose rounded checksum differs
// marks the op that produces garbage on the device. Traces the prompt
// processing (multi-column GEMM path) and two single-token decodes (GEMV).
// ---------------------------------------------------------------------------

namespace {

struct trace_state {
    FILE * f = nullptr;
    int    decode_no = 0;          // current llama_decode call (0 = warmup)
    int64_t node_idx = 0;          // node counter inside the current decode
    std::vector<uint8_t> staging;  // staging copy for non-host buffers
};

bool trace_cb(struct ggml_tensor * t, bool ask, void * user_data) {
    trace_state * st = (trace_state *) user_data;

    if (ask) {
        // subscribe to the nodes of the traced decodes only; false lets the
        // scheduler batch the remaining nodes the usual way
        return st->decode_no > 0;
    }

    const bool is_host = ggml_backend_buffer_is_host(t->buffer);
    const uint8_t * data;
    if (is_host) {
        data = (const uint8_t *) t->data;
    } else {
        const size_t n_bytes = ggml_nbytes(t);
        st->staging.resize(n_bytes);
        ggml_backend_tensor_get(t, st->staging.data(), 0, n_bytes);
        data = st->staging.data();
    }

    const int64_t * ne = t->ne;
    const size_t * nb = t->nb;
    const enum ggml_type type = t->type;
    const bool is_float = (type == GGML_TYPE_F32 || type == GGML_TYPE_F16 || type == GGML_TYPE_BF16);

    // rows are contiguous for every ggml type, so hashing row by row skips
    // the (platform-dependent) padding between rows of non-contiguous views
    uint64_t exact = 1469598103934665603ULL;
    uint64_t round = 1469598103934665603ULL;
    double sum = 0.0, maxabs = 0.0;
    float first4[4] = { 0, 0, 0, 0 };
    int64_t got4 = 0;
    bool has_nan = false;

    const size_t row_bytes = ggml_row_size(type, ne[0]);
    for (int64_t i3 = 0; i3 < ne[3]; i3++) {
        for (int64_t i2 = 0; i2 < ne[2]; i2++) {
            for (int64_t i1 = 0; i1 < ne[1]; i1++) {
                const uint8_t * row = data + i3 * nb[3] + i2 * nb[2] + i1 * nb[1];
                exact ^= fnv1a(row, row_bytes);
                exact *= 1099511628211ULL;
                if (!is_float) continue;
                for (int64_t i0 = 0; i0 < ne[0]; i0++) {
                    float v = 0;
                    const uint8_t * p = row + i0 * nb[0];
                    switch (type) {
                        case GGML_TYPE_F32: v = *(const float *) p; break;
                        case GGML_TYPE_F16: v = ggml_fp16_to_fp32(*(const ggml_fp16_t *) p); break;
                        default:            v = ggml_bf16_to_fp32(*(const ggml_bf16_t *) p); break;
                    }
                    if (std::isnan(v)) has_nan = true;
                    sum += v;
                    const double a = v < 0 ? -(double) v : (double) v;
                    if (a > maxabs) maxabs = a;
                    if (got4 < 4) first4[got4++] = v;
                    const int64_t q = (int64_t)(v * 10000.0f + (v < 0 ? -0.5f : 0.5f));
                    uint8_t b[8];
                    for (int k = 0; k < 8; k++) b[k] = (uint8_t)((uint64_t) q >> (8 * k));
                    round ^= fnv1a(b, 8);
                    round *= 1099511628211ULL;
                }
            }
        }
    }
    if (!is_float) round = exact;

    const char * buft_name = "null";
    if (t->buffer) {
        buft_name = ggml_backend_buft_name(ggml_backend_buffer_get_type(t->buffer));
    }

    fprintf(st->f, "#%04d d%d %-12s %-7s %-14s %-30s ne=[%lld,%lld,%lld,%lld] ex=%016llx rd=%016llx s=%.8g m=%.8g f4=[%.5f %.5f %.5f %.5f]%s\n",
            (int) (st->node_idx++ & 0xffff), st->decode_no, ggml_op_desc(t), ggml_type_name(type),
            buft_name, t->name, (long long) ne[0], (long long) ne[1], (long long) ne[2], (long long) ne[3],
            (unsigned long long) exact, (unsigned long long) round, sum, maxabs,
            first4[0], first4[1], first4[2], first4[3], has_nan ? " <<NAN" : "");
    fflush(st->f);

    // must keep going: false here would abort the rest of the split
    return true;
}

} // namespace

void ailocal_trace_model(const char * model_path, const char * out_path, const char * backend_dir) {
    trace_state st;
    st.f = fopen(out_path, "w");
    if (!st.f) return;

    llama_backend_init();
    // With GGML_BACKEND_DL the backend .so are plugins: the plain
    // ggml_backend_load_all() only finds them on the default search path
    // (true on PC, false on Android). Pass the app lib dir when present.
    if (backend_dir && *backend_dir) {
        ggml_backend_load_all_from_path(backend_dir);
    } else {
        ggml_backend_load_all();
    }

    llama_model_params mparams = llama_model_default_params();
    mparams.n_gpu_layers = 0;  // trace the CPU path: where the garbage shows
    // AILOCAL_CPU_ONLY=1 gives the model an empty device list: with a GPU
    // device registered, llama.cpp offloads parts of the graph even at
    // n_gpu_layers=0, and the CPU-only trace must be compared against a
    // CPU-only reference.
    static ggml_backend_dev_t cpu_only_devices[1] = { nullptr };
    if (const char * cpu_only = getenv("AILOCAL_CPU_ONLY"); cpu_only && *cpu_only && strcmp(cpu_only, "0") != 0) {
        mparams.devices = cpu_only_devices;
    }
    llama_model * model = llama_model_load_from_file(model_path, mparams);
    if (!model) {
        fprintf(st.f, "TRACE: model load failed\n");
        fclose(st.f);
        return;
    }

    llama_context_params cparams = llama_context_default_params();
    // same configuration as the app's first attempt ("fa+q8_0")
    cparams.n_ctx             = 8192;
    cparams.n_batch           = 2048;
    cparams.n_ubatch          = 512;
    cparams.n_threads         = 4;
    cparams.n_threads_batch   = 4;
    cparams.embeddings        = true;
    cparams.flash_attn_type   = LLAMA_FLASH_ATTN_TYPE_ENABLED;
    cparams.type_k            = GGML_TYPE_Q8_0;
    cparams.type_v            = GGML_TYPE_Q8_0;
    cparams.cb_eval           = trace_cb;
    cparams.cb_eval_user_data = &st;

    llama_context * ctx = llama_init_from_model(model, cparams);
    if (!ctx) {
        fprintf(st.f, "TRACE: context creation failed\n");
        llama_model_free(model);
        fclose(st.f);
        return;
    }
    const llama_vocab * vocab = llama_model_get_vocab(model);

    // Fixed prompt, byte-identical on PC and device; long enough to make the
    // prompt processing a real multi-column GEMM batch.
    static const char * PROMPT =
        "Sei Sparky, l'assistente vocale di un piccolo robot portatile con schermo touch. "
        "Rispondi in italiano, con precisione e cortesia, in due o tre frasi. "
        "Se la richiesta e' ambigua fai una sola domanda breve di chiarimento. "
        "Non inventare nulla: se non sai, dillo con semplicita'. "
        "In una frase, spiega cos'e il sole. "
        "Ricorda: il robot ha una piccola batteria, due motori nelle ruote, un altoparlante "
        "e un microfono. Parla come un amico, non come un manuale tecnico.";

    std::vector<llama_token> toks(strlen(PROMPT) + 8);
    int n = llama_tokenize(vocab, PROMPT, (int) strlen(PROMPT), toks.data(), (int) toks.size(), true, true);
    if (n < 0) {
        toks.resize((size_t) -n);
        n = llama_tokenize(vocab, PROMPT, (int) strlen(PROMPT), toks.data(), (int) toks.size(), true, true);
    }
    toks.resize((size_t) n);

    fprintf(st.f, "TRACE model=%s n_tokens=%d ids=", model_path, n);
    for (int i = 0; i < n; i++) fprintf(st.f, "%s%d", i ? "," : "", toks[(size_t) i]);
    fprintf(st.f, "\n");
    fflush(st.f);

    const int n_vocab = llama_vocab_n_tokens(vocab);

    // 1) prompt processing: the multi-column (GEMM) path
    st.decode_no = 1;
    st.node_idx = 0;
    {
        llama_batch batch = llama_batch_get_one(toks.data(), n);
        if (llama_decode(ctx, batch) != 0) {
            fprintf(st.f, "TRACE: prompt decode failed\n");
        }
    }

    // 2) two single-token decodes: the GEMV path
    for (int step = 0; step < 2; step++) {
        const float * logits = llama_get_logits_ith(ctx, -1);
        if (!logits) {
            fprintf(st.f, "TRACE: no logits\n");
            break;
        }
        int best = 0;
        for (int i = 1; i < n_vocab; i++) {
            if (logits[i] > logits[best]) best = i;
        }
        fprintf(st.f, "TRACE step=%d token=%d logit=%.6f\n", step, best, logits[best]);
        fflush(st.f);
        st.decode_no = 2 + step;
        st.node_idx = 0;
        llama_token id = (llama_token) best;
        llama_batch batch = llama_batch_get_one(&id, 1);
        if (llama_decode(ctx, batch) != 0) {
            fprintf(st.f, "TRACE: decode step %d failed\n", step);
            break;
        }
    }

    // 3) final fingerprint of embeddings and logits (cross-check between runs)
    {
        if (const float * emb = llama_get_embeddings_ith(ctx, -1)) {
            double mx = 0;
            for (int i = 0; i < 2048; i++) {
                const double a = emb[i] < 0 ? -emb[i] : emb[i];
                if (a > mx) mx = a;
            }
            fprintf(st.f, "TRACE emb first8:");
            for (int i = 0; i < 8; i++) fprintf(st.f, " %.6f", emb[i]);
            fprintf(st.f, " maxabs=%.6f\n", mx);
        }
        if (const float * logits = llama_get_logits_ith(ctx, -1)) {
            std::vector<std::pair<float, int>> v((size_t) n_vocab);
            for (int i = 0; i < n_vocab; i++) v[(size_t) i] = { logits[i], i };
            std::partial_sort(v.begin(), v.begin() + 5, v.end(), std::greater<std::pair<float, int>>());
            fprintf(st.f, "TRACE logits top5:");
            for (int i = 0; i < 5; i++) {
                char piece[64];
                const int32_t m = llama_token_to_piece(vocab, v[(size_t) i].second, piece, (int32_t) sizeof(piece), 0, false);
                fprintf(st.f, " [%d:'%s' %.4f]", v[(size_t) i].second, m > 0 ? piece : "?", v[(size_t) i].first);
            }
            fprintf(st.f, "\n");
        }
    }
    fflush(st.f);

    // no llama_backend_free(): in the app the backends must survive this
    llama_free(ctx);
    llama_model_free(model);
    fclose(st.f);
}
