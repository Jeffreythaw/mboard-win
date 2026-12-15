cmake_minimum_required(VERSION 3.16)
project(mboard-local-translator LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

include(FetchContent)
set(SPM_ENABLE_SHARED OFF CACHE BOOL "" FORCE)
set(SPM_ENABLE_TCMALLOC OFF CACHE BOOL "" FORCE)
FetchContent_Declare(
  sentencepiece
  URL https://github.com/google/sentencepiece/archive/refs/tags/v0.2.1.tar.gz
  URL_HASH SHA256=c1a59e9259c9653ad0ade653dadff074cd31f0a6ff2a11316f67bee4189a8f1b
)
FetchContent_MakeAvailable(sentencepiece)

add_executable(mboard-local-translator
  main.cpp
  EnglishTranslator.cpp
)
target_include_directories(mboard-local-translator PRIVATE
  ${CMAKE_CURRENT_SOURCE_DIR}
  ${sentencepiece_SOURCE_DIR}/src
)
target_link_libraries(mboard-local-translator PRIVATE sentencepiece-static)

if(MSVC)
  target_compile_options(mboard-local-translator PRIVATE /O2 /EHsc)
else()
  target_compile_options(mboard-local-translator PRIVATE -O3)
endif()

install(TARGETS mboard-local-translator RUNTIME DESTINATION Helpers)
