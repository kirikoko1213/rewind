import java.net.URI

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

val coreCommit = rootProject.file("../native/fceumm.commit").readText().trim()
require(coreCommit.matches(Regex("[0-9a-f]{40}")))

val updateServer = providers.environmentVariable("FC_UPDATE_BASE_URL")
    .orElse("http://123.57.3.96:10107").get().trim().trimEnd('/')
val updateUri = URI(updateServer)
require(updateUri.scheme in setOf("http", "https") && updateUri.host != null &&
    updateUri.rawPath.isEmpty() && updateUri.rawUserInfo == null &&
    updateUri.rawQuery == null && updateUri.rawFragment == null) {
    "FC_UPDATE_BASE_URL 必须填写 kr-stack 的 HTTP 或 HTTPS 服务根地址"
}
val releaseVersionCode = providers.environmentVariable("FC_ANDROID_VERSION_CODE").map {
    requireNotNull(it.toIntOrNull()?.takeIf { code -> code > 0 }) { "FC_ANDROID_VERSION_CODE 必须是正整数" }
}
val releaseVersionName = providers.environmentVariable("FC_ANDROID_VERSION_NAME")
val releaseKeystore = providers.environmentVariable("FC_ANDROID_KEYSTORE").orNull

android {
    namespace = "dev.gamesimulation.fc"
    compileSdk = 36
    ndkVersion = "28.2.13676358"

    defaultConfig {
        applicationId = "dev.gamesimulation.fc"
        minSdk = 26
        targetSdk = 36
        versionCode = 7
        versionName = "0.7.0"
        ndk { abiFilters += setOf("arm64-v8a", "x86_64") }
        externalNativeBuild {
            ndkBuild { arguments += "CORE_COMMIT=$coreCommit" }
        }
        buildConfigField("String", "CORE_COMMIT", "\"$coreCommit\"")
        buildConfigField("String", "UPDATE_BASE_URL", "\"\"")
        manifestPlaceholders["appLabel"] = "FC 游戏库（测试版）"
    }

    if (releaseKeystore != null) {
        signingConfigs.create("production") {
            storeFile = rootProject.file(releaseKeystore)
            storePassword = providers.environmentVariable("FC_ANDROID_KEYSTORE_PASSWORD").get()
            keyAlias = providers.environmentVariable("FC_ANDROID_KEY_ALIAS").get()
            keyPassword = providers.environmentVariable("FC_ANDROID_KEY_PASSWORD").get()
        }
    }

    buildTypes.named("release") {
        applicationIdSuffix = ".release"
        manifestPlaceholders["appLabel"] = "FC 游戏库"
        buildConfigField("String", "UPDATE_BASE_URL", "\"$updateServer\"")
        signingConfig = signingConfigs.findByName("production")
    }

    externalNativeBuild {
        ndkBuild { path = file("src/main/jni/Android.mk") }
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
}

androidComponents.onVariants(androidComponents.selector().withBuildType("release")) { variant ->
    variant.outputs.forEach { output ->
        if (releaseVersionCode.isPresent) output.versionCode.set(releaseVersionCode)
        if (releaseVersionName.isPresent) output.versionName.set(releaseVersionName)
    }
}

kotlin { jvmToolchain(17) }

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.10.01"))
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.compose.material3:material3")
    testImplementation("junit:junit:4.13.2")
}
