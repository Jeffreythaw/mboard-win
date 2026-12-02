#pragma once
#include <windows.h>

// {8E4C7A91-6B2F-4E3A-9C14-2F7D8B5A1E01}
static const CLSID CLSID_MBoardTextService =
    { 0x8e4c7a91, 0x6b2f, 0x4e3a, { 0x9c, 0x14, 0x2f, 0x7d, 0x8b, 0x5a, 0x1e, 0x01 } };

// {8E4C7A91-6B2F-4E3A-9C14-2F7D8B5A1E02}
static const GUID GUID_MBoardProfile =
    { 0x8e4c7a91, 0x6b2f, 0x4e3a, { 0x9c, 0x14, 0x2f, 0x7d, 0x8b, 0x5a, 0x1e, 0x02 } };

// Myanmar (my-MM) LANGID = 0x0455
static const LANGID MBOARD_LANGID = 0x0455;
static const wchar_t* const MBOARD_PIPE_NAME = L"\\\\.\\pipe\\MBoardWinEngine";
static const wchar_t* const MBOARD_DESC = L"MBoard (Pyidaungsu MM + English)";
