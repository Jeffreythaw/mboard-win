cmake_minimum_required(VERSION 3.20)
project(MBoardTSF LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(MBoardTSF SHARED
    DllMain.cpp
    TextService.cpp
    IpcClient.cpp
    MBoardTSF.def
)

target_compile_definitions(MBoardTSF PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN)
target_link_libraries(MBoardTSF PRIVATE ole32 oleaut32 advapi32 user32 uuid)
