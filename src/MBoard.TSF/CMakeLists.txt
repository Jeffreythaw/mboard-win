cmake_minimum_required(VERSION 3.20)
project(MBoardTSF LANGUAGES CXX RC)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

if(MSVC)
    # Static CRT: the DLL loads into every app (incl. Store apps) without needing the VC++ redistributable.
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

add_library(MBoardTSF SHARED
    DllMain.cpp
    TextService.cpp
    DisplayAttribute.cpp
    IpcClient.cpp
    MBoardTSF.def
    MBoardTSF.rc
)

target_compile_definitions(MBoardTSF PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
if(MSVC)
    target_compile_options(MBoardTSF PRIVATE /W4 /permissive-)
endif()
target_link_libraries(MBoardTSF PRIVATE ole32 oleaut32 advapi32 user32 uuid)
