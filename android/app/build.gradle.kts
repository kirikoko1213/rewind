import java.net.URI
import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

val coreCommit = rootProject.file("../native/fceumm.commit").readText().trim()
require(coreCommit.matches(Regex("[0-9a-f]{40}")))

val updateServer = providers.environmentVariable("REWIND_ANDROID_UPDATE_BASE_URL")
    .orElse("http://oss-kr-rewind.kinokoko.online/android").get().trim().trimEnd('/')
val updateUri = URI(updateServer)
require(updateUri.scheme in setOf("http", "https") && updateUri.host != null &&
    updateUri.rawPath == "/android" && updateUri.rawUserInfo == null &&
    updateUri.rawQuery == null && updateUri.rawFragment == null) {
    "REWIND_ANDROID_UPDATE_BASE_URL 必须指向 HTTP 或 HTTPS 的 /android 更新目录"
}
val publishedVersion = Properties().apply {
    val versionFile = rootProject.layout.projectDirectory.file(".published-release.properties")
    load(providers.fileContents(versionFile).asText.orElse("").get().reader())
}
fun versionCode(value: String) = requireNotNull(value.toIntOrNull()?.takeIf { it in 1..2_100_000_000 }) {
    "Android 版本号必须为 1 到 2100000000 的整数"
}
val configuredCode = providers.environmentVariable("REWIND_ANDROID_VERSION_CODE").orElse("10").map(::versionCode).get()
val configuredName = providers.environmentVariable("REWIND_ANDROID_VERSION_NAME").orElse("0.10.0").get()
val publishedCode = publishedVersion.getProperty("versionCode")?.let(::versionCode) ?: 0
val releaseVersionCode = providers.gradleProperty("rewindVersionCode").map(::versionCode)
    .orElse(maxOf(configuredCode, publishedCode))
val releaseVersionName = providers.gradleProperty("rewindVersionName").orElse(
    if (publishedCode > configuredCode) publishedVersion.getProperty("versionName") else configuredName,
)
val releaseKeystore = providers.environmentVariable("REWIND_ANDROID_KEYSTORE").orNull
providers.environmentVariable("REWIND_ANDROID_BUILD_DIRECTORY").orNull?.let {
    layout.buildDirectory.set(file(it))
}
val cloudServer = providers.environmentVariable("REWIND_CLOUD_BASE_URL").orNull
    ?.trim()?.trimEnd('/')?.takeIf { it.isNotEmpty() }?.let { configured ->
        val uri = URI(configured)
        require(uri.scheme?.lowercase() in setOf("http", "https") && uri.host != null &&
            (uri.port == -1 || uri.port in 1..65535) && uri.rawUserInfo == null &&
            uri.rawQuery == null && uri.rawFragment == null) {
            "REWIND_CLOUD_BASE_URL 必须填写游戏后端的 HTTP 或 HTTPS 服务地址"
        }
        uri.toASCIIString()
    }
require(releaseKeystore == null || cloudServer != null) { "签名正式版需要配置 REWIND_CLOUD_BASE_URL" }

android {
    namespace = "dev.gamesimulation.fc"
    compileSdk = 36
    ndkVersion = "28.2.13676358"

    defaultConfig {
        applicationId = "dev.gamesimulation.fc"
        minSdk = 26
        targetSdk = 36
        versionCode = 10
        versionName = "0.10.0"
        ndk { abiFilters += setOf("arm64-v8a", "x86_64") }
        externalNativeBuild {
            ndkBuild { arguments += "CORE_COMMIT=$coreCommit" }
        }
        buildConfigField("String", "CORE_COMMIT", "\"$coreCommit\"")
        buildConfigField("String", "UPDATE_BASE_URL", "\"\"")
        buildConfigField("String", "CLOUD_BASE_URL", "\"${cloudServer ?: "http://127.0.0.1:18766"}\"")
        manifestPlaceholders["appLabel"] = "Rewind 测试版"
    }

    if (releaseKeystore != null) {
        signingConfigs.create("production") {
            storeFile = rootProject.file(releaseKeystore)
            storePassword = providers.environmentVariable("REWIND_ANDROID_KEYSTORE_PASSWORD").get()
            keyAlias = providers.environmentVariable("REWIND_ANDROID_KEY_ALIAS").get()
            keyPassword = providers.environmentVariable("REWIND_ANDROID_KEY_PASSWORD").get()
        }
    }

    buildTypes.named("release") {
        applicationIdSuffix = ".release"
        manifestPlaceholders["appLabel"] = "Rewind"
        buildConfigField("String", "UPDATE_BASE_URL", "\"$updateServer\"")
        buildConfigField("String", "CLOUD_BASE_URL", "\"${cloudServer.orEmpty()}\"")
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
    testImplementation("org.json:json:20240303")
}
