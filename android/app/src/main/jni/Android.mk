LOCAL_PATH := $(call my-dir)
ROOT := $(abspath $(LOCAL_PATH)/../../../../../)
CORE_DIR := $(ROOT)/native/fceumm/src
WANT_32BPP := 1
include $(ROOT)/native/fceumm/Makefile.common

include $(CLEAR_VARS)
LOCAL_MODULE := game_simulation
LOCAL_SRC_FILES := android_bridge.c ../../../../../native/fc_host.c $(SOURCES_C:$(LOCAL_PATH)/%=%)
LOCAL_SRC_FILES += xbrz_bridge.cpp ../../../../../pc/native/xbrz/xbrz.cpp
LOCAL_CPPFLAGS := -std=c++17 -O3 -I$(ROOT)/pc/native
LOCAL_C_INCLUDES := $(ROOT)/native
LOCAL_CFLAGS := $(COREDEFINES) $(INCFLAGS) -UPATH_MAX
LOCAL_LDLIBS := -ljnigraphics -lm
include $(BUILD_SHARED_LIBRARY)
