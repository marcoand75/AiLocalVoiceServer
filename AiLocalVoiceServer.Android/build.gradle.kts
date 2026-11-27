// The wrapper in gradle/wrapper pins Gradle 8.14.3 (the version validated with
// the Android SDK and AGP 8.9.2), so a clean checkout builds without a local
// Gradle installation: just run ./gradlew (or gradlew.bat on Windows).
plugins {
    id("com.android.application") version "8.9.2" apply false
    id("org.jetbrains.kotlin.android") version "2.4.21" apply false
    id("org.jetbrains.kotlin.plugin.compose") version "2.1.20" apply false
    id("org.jetbrains.kotlin.plugin.serialization") version "2.1.20" apply false
}