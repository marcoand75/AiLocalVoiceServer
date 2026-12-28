<#
.SYNOPSIS
    Compila llama.cpp + mtmd + il bridge JNI per Android arm64-v8a e li copia
    in app/src/main/jniLibs/arm64-v8a.

.DESCRIPTION
    Il progetto Gradle NON compila il codice nativo: le .so vengono prodotte
    qui e droppate in app/src/main/jniLibs. Lo script esegue l'intera catena:

      1. cmake configure di llama.cpp (GGML_BACKEND_DL=ON, BUILD_SHARED_LIBS=ON)
         con -Vulkan per aggiungere il backend Vulkan come plugin
      2. cmake --build dei target llama, llama-common, mtmd e (con Vulkan) ggml-vulkan
      3. strip delle .so con llvm-strip dell'NDK
      4. compilazione di app/src/main/cpp/llama_jni.cpp con il clang++ dell'NDK
      5. copia di tutte le .so in app/src/main/jniLibs/arm64-v8a

    Con -Vulkan il backend GPU viene compilato come plugin (libggml-vulkan.so):
    a runtime l'app lo carica con ggml_backend_load_all_from_path() e, se il
    device non ha un driver Vulkan utilizzabile, ricade sul CPU (-ngl 0).

.PARAMETER Vulkan
    Compila anche il backend Vulkan (richiede il Vulkan SDK).

.PARAMETER NdkVersion
    Versione dell'NDK nella cartella SDK (default 29.0.13846066).

.PARAMETER VulkanSdk
    Cartella del Vulkan SDK (default: variabile VULKAN_SDK o C:\VulkanSDK\1.4.363.0).

.PARAMETER Jobs
    Job di compilazione (default: numero di CPU).

.PARAMETER LlamaCppDir
    Checkout di llama.cpp (default: native/llama.cpp).

.EXAMPLE
    .\build-native.ps1 -Vulkan
    .\gradlew.bat :app:assembleDebug
#>
[CmdletBinding()]
param(
    [switch]$Vulkan,
    [switch]$OpenCL,
    [string]$NdkVersion = "29.0.13846066",
    [string]$VulkanSdk = "",
    [string]$LlamaCppDir = "native/llama.cpp",
    [int]$Jobs = 0,
    [switch]$SkipJni,
    [switch]$NoCpuRepack,
    [switch]$StaticBackends
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

function Say($msg) { Write-Host "[build-native] $msg" }

# ---------------------------------------------------------------- toolchain

$sdk = if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } elseif ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
$ndk = Join-Path $sdk "ndk\$NdkVersion"
$toolchain = Join-Path $ndk "build\cmake\android.toolchain.cmake"
$clang = Join-Path $ndk "toolchains\llvm\prebuilt\windows-x86_64\bin\aarch64-linux-android26-clang++.cmd"
$strip = Join-Path $ndk "toolchains\llvm\prebuilt\windows-x86_64\bin\llvm-strip.exe"

if (-not (Test-Path -LiteralPath $toolchain)) { throw "NDK non trovato: $toolchain" }
if (-not (Test-Path -LiteralPath $clang)) { throw "clang++ non trovato: $clang" }

$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake) { throw "cmake non trovato nel PATH" }

# Ninja: senza, i generatori "Unix Makefiles" funzionano ma sono molto piu' lenti.
$ninja = (Get-Command ninja -ErrorAction SilentlyContinue).Source
if (-not $ninja) {
    $guess = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Filter "ninja.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if ($guess) { $ninja = $guess }
}
$generator = if ($ninja) { "Ninja" } else { "Unix Makefiles" }

# Il generatore degli shader Vulkan gira sull'host (non sul target Android):
# llama.cpp rileva da solo il compilatore host, ma ninja deve essere nel PATH.
if ($ninja) {
    $ninjaDir = Split-Path -Parent $ninja
    if ($env:PATH -notlike "*$ninjaDir*") { $env:PATH = "$ninjaDir;$env:PATH" }
}

if ($Jobs -le 0) { $Jobs = [int]$env:NUMBER_OF_PROCESSORS }

$llama = (Resolve-Path -LiteralPath $LlamaCppDir).Path
$build = if ($Vulkan -and $OpenCL) { "build-android-vulkan-opencl" }
    elseif ($Vulkan) { "build-android-vulkan" }
    elseif ($OpenCL) { "build-android-opencl" }
    else { "build-android" }
$buildDir = Join-Path $llama $build
$stripped = Join-Path $buildDir "stripped"
$jniLibs = Join-Path $root "app\src\main\jniLibs\arm64-v8a"

Say "llama.cpp: $llama"
Say "build:      $buildDir"
Say "generator:  $generator"

# ---------------------------------------------------------------- patches
# native/ e' gitignored: il clone di llama.cpp (~655 MB) non sta nel repo e va
# rifatto da zero. Le modifiche locali necessarie al build Android stanno in
# patches/ e vengono applicate al clone prima di compilare.
$patchesDir = Join-Path $root "patches"
if (Test-Path -LiteralPath $patchesDir) {
    $patchFiles = @(Get-ChildItem $patchesDir -Filter "*.patch" | Sort-Object Name)
    if ($patchFiles.Count -gt 0) {
        if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
            throw "git non trovato nel PATH: serve per applicare le patch a llama.cpp"
        }
        foreach ($patch in $patchFiles) {
            Say "patch: $($patch.Name)"
            & git -C $llama apply --reverse --check $patch.FullName 2>$null
            if ($LASTEXITCODE -eq 0) {
                Say "  gia' applicata"
                continue
            }
            & git -C $llama apply --check $patch.FullName
            if ($LASTEXITCODE -ne 0) {
                throw "patch non applicabile a questo clone di llama.cpp: $($patch.Name)"
            }
            & git -C $llama apply $patch.FullName
            if ($LASTEXITCODE -ne 0) { throw "applicazione fallita: $($patch.Name)" }
            Say "  applicata"
        }
    }
}

# ---------------------------------------------------------------- configure

$backendDlFlag = if ($StaticBackends) { "OFF" } else { "ON" }
$cpuRepackFlag = if ($NoCpuRepack) { "OFF" } else { "ON" }
$openclFlag = if ($OpenCL) { "ON" } else { "OFF" }

$args = @(
    "-S", $llama, "-B", $buildDir, "-G", $generator,
    "-DCMAKE_TOOLCHAIN_FILE=$toolchain",
    "-DANDROID_ABI=arm64-v8a",
    "-DANDROID_PLATFORM=android-26",
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_SHARED_LIBS=ON",
    # I backend CPU e GPU possono essere plugin dinamici (dlopen) oppure
    # statici dentro libggml.so: con -StaticBackends si linka tutto in una
    # sola libreria (meno parti mobili sul device).
    "-DGGML_BACKEND_DL=$backendDlFlag",
    "-DGGML_NATIVE=OFF",
    "-DGGML_OPENCL=$openclFlag",
    # OpenMP va disattivato: con GGML_OPENMP=ON ggml-base linka libomp.so,
    # che non esiste su Android (bionic non la fornisce) e il dlopen di
    # libailocal_llama.so fallisce con "library libomp.so not found".
    "-DGGML_OPENMP=OFF",
    # llamafile/tinyBLAS e' un percorso ottimizzato per x86: su ARM non porta
    # benefici e aggiunge codice non testato. Allineato al build CPU-only.
    "-DGGML_LLAMAFILE=OFF",
    # Il repack del backend CPU (varianti ARM ottimizzate per i quanti) e'
    # opzionale: con -NoCpuRepack si usa il percorso di dequantizzazione
    # generico, piu' lento ma senza i kernel repack.
    "-DGGML_CPU_REPACK=$cpuRepackFlag",
    "-DLLAMA_BUILD_COMMON=ON",
    "-DLLAMA_BUILD_MTMD=ON",
    "-DLLAMA_BUILD_EXAMPLES=OFF",
    "-DLLAMA_BUILD_SERVER=OFF",
    "-DLLAMA_BUILD_TESTS=OFF",
    "-DLLAMA_BUILD_TOOLS=OFF"
)
if ($ninja) { $args += "-DCMAKE_MAKE_PROGRAM=$ninja" }

if ($OpenCL) {
    $openclHeaders = Join-Path $root "native\opencl\headers"
    $openclLib = Join-Path $root "native\opencl\build-loader\libOpenCL.so"
    if (-not (Test-Path -LiteralPath $openclHeaders)) { throw "OpenCL headers non trovati: $openclHeaders" }
    if (-not (Test-Path -LiteralPath $openclLib)) { throw "libOpenCL.so non trovata: $openclLib" }
    $pythonExe = (Get-Command python -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
    if ($pythonExe) { $args += "-DPython3_EXECUTABLE=$pythonExe" }
    $args += @(
        "-DOpenCL_INCLUDE_DIR=$openclHeaders",
        "-DOpenCL_LIBRARY=$openclLib",
        "-DGGML_OPENCL_USE_ADRENO_KERNELS=ON",
        "-DGGML_OPENCL_USE_ADRENO_BIN_KERNELS=OFF",
        "-DGGML_OPENCL_ADRENO_BIN_KERNELS_FETCH=OFF"
    )
}

if ($Vulkan) {
    if (-not $VulkanSdk) { $VulkanSdk = if ($env:VULKAN_SDK) { $env:VULKAN_SDK } else { "C:\VulkanSDK\1.4.363.0" } }
    if (-not (Test-Path -LiteralPath $VulkanSdk)) { throw "Vulkan SDK non trovato: $VulkanSdk" }
    $env:VULKAN_SDK = $VulkanSdk
    $spirv = Join-Path $VulkanSdk "Lib\cmake\SPIRV-Headers"
    $glslc = Join-Path $VulkanSdk "Bin\glslc.exe"
    if (-not (Test-Path -LiteralPath $glslc)) { throw "glslc non trovato: $glslc" }
    $args += @(
        "-DGGML_VULKAN=ON",
        "-DSPIRV-Headers_DIR=$spirv",
        "-DVulkan_GLSLC_EXECUTABLE=$glslc"
    )
    $glslang = Join-Path $VulkanSdk "Bin\glslangValidator.exe"
    if (Test-Path -LiteralPath $glslang) { $args += "-DVulkan_GLSLANG_VALIDATOR_EXECUTABLE=$glslang" }
}

Say "configure..."
& $cmake @args
if ($LASTEXITCODE -ne 0) { throw "cmake configure fallito ($LASTEXITCODE)" }

# ---------------------------------------------------------------- build

$targets = @("llama", "llama-common", "mtmd")
if ($Vulkan) { $targets += "ggml-vulkan" }
if ($OpenCL) { $targets += "ggml-opencl" }
Say "build ($($targets -join ', ')) -j $Jobs"
& $cmake --build $buildDir --target $targets -j $Jobs
if ($LASTEXITCODE -ne 0) { throw "cmake build fallito ($LASTEXITCODE)" }

# ---------------------------------------------------------------- strip

New-Item -ItemType Directory -Force -Path $stripped | Out-Null
Get-ChildItem (Join-Path $buildDir "bin") -Filter "*.so" | ForEach-Object {
    $dest = Join-Path $stripped $_.Name
    Copy-Item $_.FullName $dest -Force
    & $strip --strip-unneeded $dest
}

# ---------------------------------------------------------------- JNI

if (-not $SkipJni) {
    Say "bridge JNI..."
    $out = Join-Path $stripped "libailocal_llama.so"
    $jniLibsLink = @("-lllama", "-lllama-common", "-lmtmd", "-lggml", "-lggml-base")
    if (-not $StaticBackends) { $jniLibsLink += "-lggml-cpu" }
    & $clang --target=aarch64-linux-android26 -std=c++17 -shared -fPIC -O2 `
        -I $llama -I (Join-Path $llama "include") `
        -I (Join-Path $llama "ggml\include") -I (Join-Path $llama "tools\mtmd") `
        (Join-Path $root "app\src\main\cpp\llama_jni.cpp") `
        (Join-Path $root "app\src\main\cpp\gguf_probe.cpp") `
        "-L$stripped" @jniLibsLink `
        -llog -landroid -static-libstdc++ `
        -o $out
    if ($LASTEXITCODE -ne 0) { throw "compilazione JNI fallita ($LASTEXITCODE)" }
    & $strip --strip-unneeded $out
}

# ---------------------------------------------------------------- deploy

New-Item -ItemType Directory -Force -Path $jniLibs | Out-Null
Remove-Item (Join-Path $jniLibs "*.so") -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $stripped "*.so") $jniLibs -Force
Say "copiate in app/src/main/jniLibs/arm64-v8a:"
Get-ChildItem $jniLibs | ForEach-Object { "  {0,12:N0} {1}" -f $_.Length, $_.Name }

# ---------------------------------------------------------------- check

# Una .so che dipende da una libreria assente su Android (libomp.so, tipico
# del build OpenMP) fa fallire il dlopen del bridge JNI a runtime: il sintomo
# e' "dlopen failed: library libomp.so not found" in logcat, molto lontano
# dalla causa. Qui si verifica subito.
$readelf = Join-Path (Split-Path -Parent $clang) "llvm-readelf.exe"
if (Test-Path -LiteralPath $readelf) {
    Say "verifica delle dipendenze ELF:"
    $forbidden = @("libomp.so", "libgomp.so")
    $bad = $false
    Get-ChildItem (Join-Path $stripped "*.so") | ForEach-Object {
        $needed = & $readelf -d $_.FullName 2>$null |
            Select-String -Pattern "NEEDED" |
            ForEach-Object { ($_.Line -split "\[")[1].TrimEnd("]") }
        $missing = $needed | Where-Object { $forbidden -contains $_ }
        if ($missing) {
            $bad = $true
            "  ATTENZIONE {0} richiede {1}" -f $_.Name, ($missing -join ", ")
        } else {
            "  ok {0} -> {1}" -f $_.Name, ($needed -join ", ")
        }
    }
    if ($bad) { throw "una libreria richiede libomp.so/libgomp.so: non esistono su Android" }
}

Say "fatto. Prossimo passo: .\gradlew.bat :app:assembleDebug"
