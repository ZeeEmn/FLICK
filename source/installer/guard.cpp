// SPDX-License-Identifier: GPL-3.0-only
// Copyright (c) 2026 ZeeEmn
#include <windows.h>
#include <msi.h>
#include <msiquery.h>
#include <tlhelp32.h>

static bool FlickRunning() {
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    HANDLE list = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (list == INVALID_HANDLE_VALUE) return false;
    PROCESSENTRY32W entry{};
    entry.dwSize = sizeof(entry);
    bool found = false;
    for (BOOL more = Process32FirstW(list, &entry); more && !found; more = Process32NextW(list, &entry)) {
        DWORD owner = 0;
        found = lstrcmpiW(entry.szExeFile, L"FLICK.exe") == 0 &&
                ProcessIdToSessionId(entry.th32ProcessID, &owner) && owner == session;
    }
    CloseHandle(list);
    return found;
}

extern "C" __declspec(dllexport) UINT __stdcall CheckFlickClosed(MSIHANDLE install) {
    // Portable copies and older versions are covered by the process check.
    HANDLE mutex = OpenMutexW(SYNCHRONIZE, FALSE, L"Local\\FLICK.Application");
    DWORD status = GetLastError();
    if (mutex) CloseHandle(mutex);
    if (mutex || status == ERROR_ACCESS_DENIED || FlickRunning()) {
        MSIHANDLE message = MsiCreateRecord(1);
        MsiRecordSetStringW(message, 0,
            L"FLICK is running. Save any replay you want to keep, then exit "
            L"FLICK from its tray menu before installing, repairing or uninstalling. "
            L"No running recorder has been closed.");
        MsiProcessMessage(install, INSTALLMESSAGE_ERROR, message);
        MsiCloseHandle(message);
        return ERROR_INSTALL_FAILURE;
    }
    return ERROR_SUCCESS;
}
