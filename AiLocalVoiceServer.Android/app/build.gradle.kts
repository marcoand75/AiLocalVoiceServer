import java.io.File
import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
    id("org.jetbrains.kotlin.plugin.serialization")
}

// Release signing: the keystore and its credentials are NEVER in the repository.
// The values come from (in order of precedence):
//   1. environment variables
//   2. Gradle properties (for example in ~/.gradle/gradle.properties)
//   3. an untracked signing.properties file in AiLocalVoiceServer.Android/
// Without them the release build produces an unsigned APK instead of failing.
val signingFile = File(rootProject.projectDir, "signing.properties")
val signingProperties = Properties().apply {
    if (signingFile.isFile) {
        signingFile.inputStream().use { load(it) }
    }
}

fun signingValue(name: String): String? =
    providers.environmentVariable(name).orNull
        ?: providers.gradleProperty(name).orNull
        ?: signingProperties.getProperty(name)

val keystorePath = signingValue("AILOCALVOICESERVER_KEYSTORE_PATH")
val keystorePassword = signingValue("AILOCALVOICESERVER_KEYSTORE_PASSWORD")
val keyAlias = signingValue("AILOCALVOICESERVER_KEY_ALIAS")
val keyPassword = signingValue("AILOCALVOICESERVER_KEY_PASSWORD")
val hasReleaseSigning =
    !keystorePath.isNullOrBlank() && !keystorePassword.isNullOrBlank() &&
    !keyAlias.isNullOrBlank() && !keyPassword.isNullOrBlank()

android {
    namespace = "dev.ailocalvoiceserver.android"
    compileSdk = 35

    defaultConfig {
        applicationId = "dev.ailocalvoiceserver.android"
        minSdk = 26
        targetSdk = 35
    versionCode = 8
    versionName = "1.3.4"

        // LFM3-Omni is a 2B Q4 model: only 64-bit ARM is worth supporting.
        ndk { abiFilters += "arm64-v8a" }
    }

    signingConfigs {
        if (hasReleaseSigning) {
            create("release") {
                // Absolute paths are used as-is; relative paths are resolved from
                // AiLocalVoiceServer.Android/ (the root project folder).
                storeFile = rootProject.file(keystorePath!!)
                storePassword = keystorePassword
                keyAlias = keyAlias
                keyPassword = keyPassword
            }
        }
    }

    buildTypes {
        release {
            if (hasReleaseSigning) {
                signingConfig = signingConfigs.getByName("release")
            }
            isMinifyEnabled = false
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }

    buildFeatures { compose = true }

    // The native library is NOT built here: llama.cpp is compiled separately and the
    // .so files are dropped into app/src/main/jniLibs/arm64-v8a (see README.md).
    sourceSets.getByName("main").jniLibs.srcDir("src/main/jniLibs")

    // GGML_BACKEND_DL dlopens libggml-cpu.so from nativeLibraryDir: the .so must be
    // real files on disk, so they are extracted at install time.
    packaging {
        jniLibs {
            useLegacyPackaging = true
        }
    }
}

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.04.01"))
    implementation("androidx.activity:activity-compose:1.10.1")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.material:material-icons-extended")
    implementation("androidx.core:core-ktx:1.16.0")
    implementation("androidx.core:core-splashscreen:1.0.1")
    implementation("androidx.documentfile:documentfile:1.0.1")
    implementation("androidx.lifecycle:lifecycle-runtime-ktx:2.9.0")

    // The same HTTP API as the Windows server, on the phone.
    implementation("io.ktor:ktor-server-core:3.1.3")
    implementation("io.ktor:ktor-server-cio:3.1.3")
    implementation("io.ktor:ktor-server-content-negotiation:3.1.3")
    implementation("io.ktor:ktor-server-cors:3.1.3")
    implementation("io.ktor:ktor-server-status-pages:3.1.3")
    implementation("io.ktor:ktor-serialization-kotlinx-json:3.6.3")
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.8.1")
    // mDNS/DNS-SD: announces the server on the LAN (same service type as the
    // desktop server, so an ESP32/other client discovers IP, port and name).
    implementation("org.jmdns:jmdns:3.5.12")
    implementation("com.microsoft.onnxruntime:onnxruntime-android:1.32.0")
}