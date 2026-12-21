cmake_minimum_required(VERSION 3.24)
project(RiseWinUI LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(rise_winui_core INTERFACE)
target_include_directories(rise_winui_core INTERFACE
    "${CMAKE_CURRENT_SOURCE_DIR}"
    "${CMAKE_CURRENT_SOURCE_DIR}/app"
    "${CMAKE_CURRENT_SOURCE_DIR}/../rise-ffi/include"
    "${CMAKE_CURRENT_SOURCE_DIR}/../rise-extension/include"
)

# rise_core is built by the Rust workspace in native/ (cargo build --release -p rise-ffi).
set(RISE_CORE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../target/release" CACHE PATH "Folder holding rise_core.dll and its import library")
set(RISE_CORE_IMPLIB "${RISE_CORE_DIR}/rise_core.dll.lib")
set(RISE_CORE_DLL "${RISE_CORE_DIR}/rise_core.dll")
# The sample native extension (cargo build --release -p rise-extension-sample), loaded by the host test.
set(RISE_EXTENSION_SAMPLE_DLL "${RISE_CORE_DIR}/rise_extension_sample.dll")

if(EXISTS "${RISE_CORE_IMPLIB}")
    enable_testing()
    add_executable(rise_winui_tests tests/rise_winui_tests.cpp)
    # RiseCoreClient.hpp parses JSON with Windows.Data.Json (C++/WinRT, from the Windows SDK).
    target_link_libraries(rise_winui_tests PRIVATE rise_winui_core "${RISE_CORE_IMPLIB}" windowsapp)
    target_compile_options(rise_winui_tests PRIVATE /EHsc /permissive-)
    add_custom_command(TARGET rise_winui_tests POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different "${RISE_CORE_DLL}" $<TARGET_FILE_DIR:rise_winui_tests>
    )
    if(EXISTS "${RISE_EXTENSION_SAMPLE_DLL}")
        add_custom_command(TARGET rise_winui_tests POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_if_different "${RISE_EXTENSION_SAMPLE_DLL}" $<TARGET_FILE_DIR:rise_winui_tests>
        )
    endif()
    add_test(NAME rise_winui_tests COMMAND rise_winui_tests)
endif()
