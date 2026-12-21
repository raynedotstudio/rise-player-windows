cmake_minimum_required(VERSION 3.24)
project(RiseWinUI LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(rise_winui_core INTERFACE)
target_include_directories(rise_winui_core INTERFACE
    "${CMAKE_CURRENT_SOURCE_DIR}"
    "${CMAKE_CURRENT_SOURCE_DIR}/app"
    "${CMAKE_CURRENT_SOURCE_DIR}/../rise-core/include"
)

set(RISE_CORE_IMPLIB "${CMAKE_CURRENT_SOURCE_DIR}/../rise-core/target/x86_64-pc-windows-msvc/release/rise_core.dll.lib")
set(RISE_CORE_DLL "${CMAKE_CURRENT_SOURCE_DIR}/../rise-core/target/x86_64-pc-windows-msvc/release/rise_core.dll")

if(EXISTS "${RISE_CORE_IMPLIB}")
    enable_testing()
    add_executable(rise_winui_tests tests/rise_winui_tests.cpp)
    target_link_libraries(rise_winui_tests PRIVATE rise_winui_core "${RISE_CORE_IMPLIB}")
    add_custom_command(TARGET rise_winui_tests POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different "${RISE_CORE_DLL}" $<TARGET_FILE_DIR:rise_winui_tests>
    )
    add_test(NAME rise_winui_tests COMMAND rise_winui_tests)
endif()
