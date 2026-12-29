#include <jni.h>
#include "xbrz/xbrz.h"

// Bitmap.getPixels returns packed ARGB. The shader swaps B/R after RGBA upload.
extern "C" JNIEXPORT jboolean JNICALL
Java_dev_gamesimulation_fc_NativeCore_scale4x(JNIEnv* env, jobject, jintArray pixels,
                                              jint width, jint height, jobject output) {
    const jlong count = static_cast<jlong>(width) * height;
    if (width <= 0 || height <= 0 || env->GetArrayLength(pixels) != count ||
        env->GetDirectBufferCapacity(output) < count * 16 * 4) return JNI_FALSE;
    auto* target = static_cast<uint32_t*>(env->GetDirectBufferAddress(output));
    if (!target) return JNI_FALSE;
    jint* source = env->GetIntArrayElements(pixels, nullptr);
    if (!source) return JNI_FALSE;
    xbrz::scale(4, reinterpret_cast<const uint32_t*>(source), target, width, height,
                xbrz::ColorFormat::ARGB_UNBUFFERED);
    env->ReleaseIntArrayElements(pixels, source, JNI_ABORT);
    return JNI_TRUE;
}
