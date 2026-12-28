#include <android/bitmap.h>
#include <jni.h>
#include "fc_host.h"

#define JNI_METHOD(name) Java_dev_gamesimulation_fc_NativeCore_##name
#define UNUSED __attribute__((unused))
#define SAVE_LIMIT (4 * 1024 * 1024)

JNIEXPORT jdoubleArray JNICALL JNI_METHOD(open)(JNIEnv *env, UNUSED jobject self, jbyteArray rom, jint region) {
    fc_set_region(region);
    jbyte *data = (*env)->GetByteArrayElements(env, rom, NULL);
    if (!data) return NULL;
    struct retro_system_av_info av;
    bool ok = fc_open(data, (*env)->GetArrayLength(env, rom), &av);
    (*env)->ReleaseByteArrayElements(env, rom, data, JNI_ABORT);
    if (!ok) return NULL;
    jdoubleArray result = (*env)->NewDoubleArray(env, 3);
    if (result) {
        jdouble numbers[] = {av.timing.fps, av.timing.sample_rate, av.geometry.aspect_ratio};
        (*env)->SetDoubleArrayRegion(env, result, 0, 3, numbers);
    } else {
        fc_close();
    }
    return result;
}

JNIEXPORT void JNICALL JNI_METHOD(close)(UNUSED JNIEnv *env, UNUSED jobject self) {
    fc_close();
}

JNIEXPORT jint JNICALL JNI_METHOD(frame)(JNIEnv *env, UNUSED jobject self, jint buttons,
                                         jobject bitmap, jshortArray audio) {
    void *pixels = NULL;
    size_t stride = 0;
    if (audio && (*env)->GetArrayLength(env, audio) < FC_AUDIO_CAPACITY) return 0;
    if (bitmap) {
        AndroidBitmapInfo info;
        if (AndroidBitmap_getInfo(env, bitmap, &info) != ANDROID_BITMAP_RESULT_SUCCESS ||
            info.width != FC_WIDTH || info.height != FC_HEIGHT ||
            info.format != ANDROID_BITMAP_FORMAT_RGBA_8888) return 0;
        if (AndroidBitmap_lockPixels(env, bitmap, &pixels) != ANDROID_BITMAP_RESULT_SUCCESS)
            return 0;
        stride = info.stride / sizeof(uint32_t);
    }
    int16_t samples[FC_AUDIO_CAPACITY];
    size_t count = fc_frame(buttons, pixels, stride, audio ? samples : NULL);
    if (bitmap) AndroidBitmap_unlockPixels(env, bitmap);
    if (audio && count) (*env)->SetShortArrayRegion(env, audio, 0, (jsize)count, samples);
    return (jint)count;
}

JNIEXPORT jbyteArray JNICALL JNI_METHOD(readSave)(JNIEnv *env, UNUSED jobject self, jboolean state) {
    size_t size = fc_storage_size(state);
    if (!size || size > SAVE_LIMIT) return NULL;
    jbyteArray result = (*env)->NewByteArray(env, (jsize)size);
    if (!result) return NULL;
    jbyte *data = (*env)->GetByteArrayElements(env, result, NULL);
    if (!data) return NULL;
    bool ok = fc_storage_read(state, data, size);
    (*env)->ReleaseByteArrayElements(env, result, data, ok ? 0 : JNI_ABORT);
    return ok ? result : NULL;
}

JNIEXPORT jboolean JNICALL JNI_METHOD(writeSave)(JNIEnv *env, UNUSED jobject self,
                                                 jboolean state, jbyteArray bytes) {
    jsize size = (*env)->GetArrayLength(env, bytes);
    if (size <= 0 || size > SAVE_LIMIT) return JNI_FALSE;
    jbyte *data = (*env)->GetByteArrayElements(env, bytes, NULL);
    if (!data) return JNI_FALSE;
    bool ok = fc_storage_write(state, data, size);
    (*env)->ReleaseByteArrayElements(env, bytes, data, JNI_ABORT);
    return ok;
}

JNIEXPORT jboolean JNICALL JNI_METHOD(setCheats)(JNIEnv *env, UNUSED jobject self, jintArray writes) {
    jsize count = (*env)->GetArrayLength(env, writes);
    if (count == 0) return fc_set_cheats(NULL, 0);
    if (count > FC_MAX_CHEAT_WRITES) return JNI_FALSE;
    jint *values = (*env)->GetIntArrayElements(env, writes, NULL);
    if (!values) return JNI_FALSE;
    bool ok = fc_set_cheats(values, (size_t)count);
    (*env)->ReleaseIntArrayElements(env, writes, values, JNI_ABORT);
    return ok;
}
