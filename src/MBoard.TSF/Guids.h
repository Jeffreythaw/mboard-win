#pragma once
#include <windows.h>

// {8E4C7A91-6B2F-4E3A-9C14-2F7D8B5A1E01}
static const CLSID CLSID_MBoardTextService =
    { 0x8e4c7a91, 0x6b2f, 0x4e3a, { 0x9c, 0x14, 0x2f, 0x7d, 0x8b, 0x5a, 0x1e, 0x01 } };

// {8E4C7A91-6B2F-4E3A-9C14-2F7D8B5A1E02}
static const GUID GUID_MBoardProfile =
    { 0x8e4c7a91, 0x6b2f, 0x4e3a, { 0x9c, 0x14, 0x2f, 0x7d, 0x8b, 0x5a, 0x1e, 0x02 } };

// {8E4C7A91-6B2F-4E3A-9C14-2F7D8B5A1E03}  underline style for the composing (marked) text
static const GUID GUID_MBoardDisplayAttributeInput =
    { 0x8e4c7a91, 0x6b2f, 0x4e3a, { 0x9c, 0x14, 0x2f, 0x7d, 0x8b, 0x5a, 0x1e, 0x03 } };

// Myanmar (my-MM) LANGID = 0x0455
static const LANGID MBOARD_LANGID = 0x0455;
static const wchar_t* const MBOARD_PIPE_NAME = L"\\\\.\\pipe\\MBoardWinEngine";
static const wchar_t* const MBOARD_DESC = L"MBoard (Pyidaungsu MM + English)";
static const wchar_t* const MBOARD_SERVER_EXE = L"MBoard.Server.exe";

// Virtual key the server injects after a mouse click on the candidate popup (VK_F24).
static const UINT MBOARD_VK_CANDIDATE_CLICK = 0x87;

#define IDI_MBOARD 101

// TSF category GUIDs, defined locally so the DLL does not depend on which SDK's uuid.lib exports them.
// GUID_TFCAT_TIP_KEYBOARD {34745C63-B2F0-4784-8B67-5E12C8701A31}
static const GUID MBOARD_TFCAT_TIP_KEYBOARD =
    { 0x34745c63, 0xb2f0, 0x4784, { 0x8b, 0x67, 0x5e, 0x12, 0xc8, 0x70, 0x1a, 0x31 } };
// GUID_TFCAT_DISPLAYATTRIBUTEPROVIDER {046B8C80-1647-40F7-9B21-B93B81AABC1B}
static const GUID MBOARD_TFCAT_DISPLAYATTRIBUTEPROVIDER =
    { 0x046b8c80, 0x1647, 0x40f7, { 0x9b, 0x21, 0xb9, 0x3b, 0x81, 0xaa, 0xbc, 0x1b } };
// GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT {13A016DF-560B-46CD-947A-4C3AF1E0E35D}: usable in Store / UWP apps
static const GUID MBOARD_TFCAT_TIPCAP_IMMERSIVESUPPORT =
    { 0x13a016df, 0x560b, 0x46cd, { 0x94, 0x7a, 0x4c, 0x3a, 0xf1, 0xe0, 0xe3, 0x5d } };
// GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT {25504FB4-7BAB-4BC1-9C69-CF81890F0EF5}: shown in the taskbar input switcher
static const GUID MBOARD_TFCAT_TIPCAP_SYSTRAYSUPPORT =
    { 0x25504fb4, 0x7bab, 0x4bc1, { 0x9c, 0x69, 0xcf, 0x81, 0x89, 0x0f, 0x0e, 0xf5 } };
// GUID_PROP_ATTRIBUTE {34B45670-7526-11D2-A147-00105A2799B5}
static const GUID MBOARD_PROP_ATTRIBUTE =
    { 0x34b45670, 0x7526, 0x11d2, { 0xa1, 0x47, 0x00, 0x10, 0x5a, 0x27, 0x99, 0xb5 } };
// GUID_PROP_INPUTSCOPE {1716D33D-BDE2-4B72-9AE8-912E2D8D5925} — defined locally (uuid.lib may omit it)
static const GUID MBOARD_PROP_INPUTSCOPE =
    { 0x1716d33d, 0xbde2, 0x4b72, { 0x9a, 0xe8, 0x91, 0x2e, 0x2d, 0x8d, 0x59, 0x25 } };
