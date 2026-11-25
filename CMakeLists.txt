cmake_minimum_required(VERSION 3.20)
project(GTStaticRecomp C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_C_STANDARD 11)
if(NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE Release)
endif()

# ---- SDL2 -------------------------------------------------------------------
set(SDL_SOURCE_DIR "" CACHE PATH "Local SDL2 source tree (optional; otherwise downloaded)")
set(SDL_STATIC ON CACHE BOOL "" FORCE)
set(SDL_SHARED OFF CACHE BOOL "" FORCE)
set(SDL_TEST OFF CACHE BOOL "" FORCE)
if(SDL_SOURCE_DIR)
  add_subdirectory(${SDL_SOURCE_DIR} ${CMAKE_BINARY_DIR}/SDL EXCLUDE_FROM_ALL)
else()
  include(FetchContent)
  FetchContent_Declare(SDL2 GIT_REPOSITORY https://github.com/libsdl-org/SDL.git GIT_TAG release-2.30.9 GIT_SHALLOW TRUE)
  FetchContent_MakeAvailable(SDL2)
endif()

# ---- libchdr (reads MAME CHD disc images directly) ---------------------------
set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(CHDR_WANT_TESTS OFF CACHE BOOL "" FORCE)
set(INSTALL_STATIC_LIBS OFF CACHE BOOL "" FORCE)
add_subdirectory(third_party/libchdr EXCLUDE_FROM_ALL)

# ---- generated code ---------------------------------------------------------
set(GEN_DIR "${CMAKE_SOURCE_DIR}/build/gen" CACHE PATH "Output of gen/recomp.py")
if(NOT EXISTS "${GEN_DIR}/func_table.c")
  message(FATAL_ERROR "Run gen/recomp.py first (see build.ps1); expected ${GEN_DIR}/func_table.c")
endif()
file(GLOB GEN_SOURCES "${GEN_DIR}/funcs_*.c" "${GEN_DIR}/func_table.c")
add_library(gt_gen STATIC ${GEN_SOURCES})
target_include_directories(gt_gen PUBLIC runtime ${GEN_DIR})
target_compile_options(gt_gen PRIVATE -O2 -g1 -fwrapv -fno-strict-aliasing -w)
option(RECOMP_CHECK_CALLS "Report static calls that clobber callee-saved registers (debug)" OFF)
if(RECOMP_CHECK_CALLS)
  target_compile_definitions(gt_gen PUBLIC RECOMP_CHECK_CALLS)
endif()

# ---- runtime ----------------------------------------------------------------
add_executable(gt
  runtime/main.cpp runtime/cpu.cpp runtime/hw.cpp runtime/bios.cpp runtime/gte.cpp
  runtime/gpu.cpp runtime/gpu_hw.cpp runtime/spu.cpp runtime/cdrom.cpp runtime/sio.cpp runtime/mdec.cpp runtime/crash.cpp runtime/hooks.cpp runtime/gt2_patches.cpp runtime/pgxp.cpp runtime/state.cpp runtime/jmp.c)
target_include_directories(gt PRIVATE runtime)
target_compile_options(gt PRIVATE -O2 -g -fwrapv -fno-strict-aliasing -Wall -Wno-unused-variable -Wno-unused-function)
target_link_libraries(gt PRIVATE gt_gen chdr-static SDL2::SDL2-static SDL2::SDL2main)
if(MINGW)
  # no ASLR: save states contain the native stack, whose return addresses must stay valid
  target_link_options(gt PRIVATE -static -mwindows -Wl,--disable-dynamicbase)
  if(CMAKE_SIZEOF_VOID_P EQUAL 4)
    # 32 bits: up to 4 GB of address space on 64-bit Windows instead of 2 GB
    target_link_options(gt PRIVATE -Wl,--large-address-aware)
  endif()
endif()

option(GT_ACHIEVEMENTS "Enable RetroAchievements casual sessions on Windows" OFF)
if(GT_ACHIEVEMENTS)
  set(RC_ROOT ${CMAKE_CURRENT_SOURCE_DIR}/third_party/rcheevos)
  file(GLOB RC_SOURCES "${RC_ROOT}/src/api/*.c" "${RC_ROOT}/src/client/*.c" "${RC_ROOT}/src/util/*.c" "${RC_ROOT}/src/runtime/*.c")
  target_sources(gt PRIVATE runtime/achievements.cpp ${RC_SOURCES})
  target_include_directories(gt PRIVATE ${RC_ROOT}/include ${RC_ROOT}/src/util)
  target_compile_definitions(gt PRIVATE GT_ACHIEVEMENTS)
  target_link_libraries(gt PRIVATE winhttp winpthread)
endif()

