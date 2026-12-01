// Diagnostic probe: verifies that the GGUF payload seen by the process is
// bit-identical to the file on disk and that the ggml dequantization of a
// quantized tensor produces the same floats on every platform.
//
// It is intentionally independent from llama.cpp's model loader so it can
// compare the *raw* data path with what the loader does.
#pragma once

#ifdef __cplusplus
extern "C" {
#endif

/**
 * Prints (to stdout) a fingerprint of the model file:
 *  - gguf metadata (tensor count, data offset, alignment)
 *  - FNV-1a checksum of the first bytes of every tensor, read with fread()
 *  - the same checksum computed over the mmap()ed file (Android/Linux)
 *  - FNV-1a of the ggml-dequantized floats of the first Q4_0/Q4_K tensor
 *  - FNV-1a of a Q8_0 quantization of a deterministic test vector
 */
void ailocal_probe_model(const char * path);

/**
 * Writes (to out_path) one compact line per node of a real model decode:
 * op, name, shape, byte-exact checksum and a rounding-tolerant checksum of
 * every computed tensor. Traces the prompt processing and two decode steps
 * on the CPU path. Diffing the PC and device traces finds the first op that
 * diverges on the device.
 *
 * backend_dir (may be null) is the app native lib dir to load the ggml
 * backend .so plugins from (GGML_BACKEND_DL). Pass null on PC, where the
 * libraries are on the default search path.
 */
void ailocal_trace_model(const char * model_path, const char * out_path, const char * backend_dir);

#ifdef __cplusplus
}
#endif
