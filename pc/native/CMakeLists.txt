cmake_minimum_required(VERSION 3.20)
project(RewindNative LANGUAGES C CXX)

set(NATIVE "${CMAKE_CURRENT_SOURCE_DIR}/../../native")
set(CORE "${NATIVE}/fceumm/src")
set(COMMON "${CORE}/drivers/libretro/libretro-common")

file(GLOB CORE_DRIVERS CONFIGURE_DEPENDS "${CORE}/boards/*.c" "${CORE}/input/*.c")
set(CORE_SOURCES
    drivers/libretro/libretro.c drivers/libretro/libretro_dipswitch.c
    cart.c cheat.c crc32.c fceu-endian.c fceu-memory.c fceu.c fds.c fds_apu.c
    file.c filter.c general.c input.c md5.c nsf.c palette.c ppu.c sound.c
    state.c video.c vsuni.c ines.c unif.c x6502.c
)
set(COMMON_SOURCES
    compat/compat_posix_string.c compat/compat_snprintf.c compat/compat_strcasestr.c
    compat/compat_strl.c compat/fopen_utf8.c encodings/encoding_utf.c file/file_path.c
    file/file_path_io.c streams/file_stream.c streams/file_stream_transforms.c
    string/stdstring.c time/rtime.c vfs/vfs_implementation.c
)
list(TRANSFORM CORE_SOURCES PREPEND "${CORE}/")
list(TRANSFORM COMMON_SOURCES PREPEND "${COMMON}/")

add_library(rewind_native SHARED rewind_native.c arcade_host.c "${NATIVE}/fc_host.c"
    ${CORE_DRIVERS} ${CORE_SOURCES} ${COMMON_SOURCES})
set_target_properties(rewind_native PROPERTIES PREFIX "" C_STANDARD 11 C_STANDARD_REQUIRED YES
    CXX_STANDARD 17 CXX_STANDARD_REQUIRED YES)
target_include_directories(rewind_native PRIVATE "${NATIVE}" "${CORE}" "${CORE}/boards"
    "${CORE}/input" "${CORE}/drivers/libretro" "${COMMON}/include")
target_compile_definitions(rewind_native PRIVATE __LIBRETRO__ FRONTEND_SUPPORTS_RGB888
    FCEU_VERSION_NUMERIC=9900 _CRT_SECURE_NO_WARNINGS)
target_sources(rewind_native PRIVATE presenter.c frame_pipeline.cpp raw_keyboard.cpp xbrz/xbrz.cpp)
target_link_libraries(rewind_native PRIVATE d3d11 dxgi d2d1 user32)
