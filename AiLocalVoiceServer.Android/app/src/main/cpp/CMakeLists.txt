# The native library is NOT built by Gradle: llama.cpp is compiled separately
# (see README.md) and the .so files are dropped into app/src/main/jniLibs.
#
# This CMakeLists is here for the day the native code moves inside the Gradle build.
# To use it, set `externalNativeBuild { cmake { path = file("src/main/cpp/CMakeLists.txt") } }`
# in app/build.gradle.kts and point LLAMA_CPP_DIR at a llama.cpp checkout.

cmake_minimum_required(VERSION 3.22.1)
project(ailocal_llama CXX C)

set(LLAMA_CPP_DIR "" CACHE PATH "Path to a llama.cpp checkout")

if(NOT LLAMA_CPP_DIR)
    message(FATAL_ERROR "Set -DLLAMA_CPP_DIR=/path/to/llama.cpp")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(ailocal_llama SHARED llama_jni.cpp gguf_probe.cpp)

target_include_directories(ailocal_llama PRIVATE
    ${LLAMA_CPP_DIR}/include
    ${LLAMA_CPP_DIR}/ggml/include
    ${LLAMA_CPP_DIR}/tools/mtmd
)

# Prebuilt static libraries from llama.cpp (built for Android arm64-v8a):
#   libllama.a, libmtmd.a, libggml.a, libggml-base.a, libggml-cpu.a
target_link_libraries(ailocal_llama
    ${LLAMA_CPP_DIR}/build-android/libllama.a
    ${LLAMA_CPP_DIR}/build-android/libmtmd.a
    ${LLAMA_CPP_DIR}/build-android/libggml.a
    ${LLAMA_CPP_DIR}/build-android/libggml-base.a
    log
    android
)