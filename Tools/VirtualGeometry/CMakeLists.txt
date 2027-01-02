cmake_minimum_required(VERSION 3.24)
project(XEngineClusterBake LANGUAGES CXX)
include(FetchContent)

# Editor tool only. No dependency is linked into any player. Offline builders
# can set FETCHCONTENT_SOURCE_DIR_MESHOPTIMIZER to a pre-fetched v1.3 tree.
set(MESHOPT_INSTALL OFF CACHE BOOL "" FORCE)
FetchContent_Declare(meshoptimizer
    URL https://codeload.github.com/zeux/meshoptimizer/tar.gz/refs/tags/v1.3
    URL_HASH SHA256=ca4f47d451201593904b9e3067fa54b65db94bc34ab5173864950862b748a145
    DOWNLOAD_EXTRACT_TIMESTAMP TRUE)
FetchContent_MakeAvailable(meshoptimizer)

add_executable(xengine-clusters main.cpp)
target_compile_features(xengine-clusters PRIVATE cxx_std_17)
target_include_directories(xengine-clusters PRIVATE "${meshoptimizer_SOURCE_DIR}/demo")
target_link_libraries(xengine-clusters PRIVATE meshoptimizer)
add_custom_command(TARGET xengine-clusters POST_BUILD COMMAND ${CMAKE_COMMAND} -E copy_if_different
    "${meshoptimizer_SOURCE_DIR}/LICENSE.md" "$<TARGET_FILE_DIR:xengine-clusters>/meshoptimizer-LICENSE.md")

option(XENGINE_CLUSTER_TESTS "Build local geometry compiler tests" OFF)
if(XENGINE_CLUSTER_TESTS)
    enable_testing()
    add_executable(test-surface-deviation TestSurfaceDeviation.cpp)
    target_compile_features(test-surface-deviation PRIVATE cxx_std_17)
    add_test(NAME SurfaceDeviation COMMAND test-surface-deviation)
    add_executable(test-layer-guard TestLayerGuard.cpp)
    target_compile_features(test-layer-guard PRIVATE cxx_std_17)
    target_link_libraries(test-layer-guard PRIVATE meshoptimizer)
    add_test(NAME LayerGuard COMMAND test-layer-guard)
endif()
