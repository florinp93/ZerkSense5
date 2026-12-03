cmake_minimum_required(VERSION 3.25)
project(ZerkOverlay LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")

set(THIRD_PARTY ${CMAKE_CURRENT_SOURCE_DIR}/../third_party)
set(IMGUI ${THIRD_PARTY}/imgui)
set(IMGUI_CORE ${IMGUI}/imgui.cpp ${IMGUI}/imgui_draw.cpp ${IMGUI}/imgui_tables.cpp ${IMGUI}/imgui_widgets.cpp)
set(COMMON_DEFINITIONS WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE IMGUI_DISABLE_DEMO_WINDOWS IMGUI_DISABLE_DEBUG_TOOLS IMGUI_DISABLE_DEFAULT_SHELL_FUNCTIONS)

add_library(minhook STATIC
    ${THIRD_PARTY}/minhook/src/buffer.c
    ${THIRD_PARTY}/minhook/src/hook.c
    ${THIRD_PARTY}/minhook/src/trampoline.c
    ${THIRD_PARTY}/minhook/src/hde/hde32.c
    ${THIRD_PARTY}/minhook/src/hde/hde64.c)
target_include_directories(minhook PUBLIC ${THIRD_PARTY}/minhook/include)
target_compile_options(minhook PRIVATE -w)

add_library(imgui_dx STATIC ${IMGUI_CORE} ${IMGUI}/backends/imgui_impl_dx11.cpp ${IMGUI}/backends/imgui_impl_dx12.cpp)
target_include_directories(imgui_dx PUBLIC ${IMGUI})
target_compile_definitions(imgui_dx PUBLIC ${COMMON_DEFINITIONS})
target_compile_options(imgui_dx PRIVATE -w)

add_library(imgui_vk STATIC ${IMGUI_CORE} ${IMGUI}/backends/imgui_impl_vulkan.cpp)
target_include_directories(imgui_vk PUBLIC ${IMGUI} ${THIRD_PARTY}/vulkan-headers/include)
target_compile_definitions(imgui_vk PUBLIC ${COMMON_DEFINITIONS} VK_NO_PROTOTYPES IMGUI_IMPL_VULKAN_NO_PROTOTYPES VK_USE_PLATFORM_WIN32_KHR)
target_compile_options(imgui_vk PRIVATE -w)

add_library(ZerkOverlay64 SHARED src/overlay.cpp src/common.cpp)
target_link_libraries(ZerkOverlay64 PRIVATE minhook imgui_dx d3d11 dxgi d3dcompiler)

add_library(ZerkVkLayer64 SHARED src/vk_layer.cpp src/common.cpp)
target_link_libraries(ZerkVkLayer64 PRIVATE minhook imgui_vk)
add_custom_command(TARGET ZerkVkLayer64 POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy_if_different ${CMAKE_CURRENT_SOURCE_DIR}/src/ZerkVkLayer64.json $<TARGET_FILE_DIR:ZerkVkLayer64>/ZerkVkLayer64.json)

add_executable(overlay_host WIN32 test/host.cpp)
target_include_directories(overlay_host PRIVATE ${THIRD_PARTY}/vulkan-headers/include)
target_compile_definitions(overlay_host PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE VK_NO_PROTOTYPES VK_USE_PLATFORM_WIN32_KHR)
target_link_libraries(overlay_host PRIVATE d3d11 d3d12 dxgi)
target_link_options(overlay_host PRIVATE /DELAYLOAD:d3d11.dll /DELAYLOAD:d3d12.dll /DELAYLOAD:dxgi.dll)
target_link_libraries(overlay_host PRIVATE delayimp)
