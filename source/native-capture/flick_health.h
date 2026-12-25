/* SPDX-License-Identifier: LGPL-2.1-or-later
 * Shared by both capture bridges: a small progress record the FLICK app can read.
 */
#ifndef FLICK_HEALTH_H
#define FLICK_HEALTH_H
#include <windows.h>
#include <cstdio>

// Mirrored by CaptureHealth.cs. Every field is a 64-bit value written atomically.
struct FlickHealthData {
    volatile LONG64 version;            // Written last, so a nonzero value means "ready".
    volatile LONG64 heartbeat;          // Increases while the capture loop is running.
    volatile LONG64 copies;             // Frames copied for the encoder.
    volatile LONG64 last_copy;          // GetTickCount64 of the newest copied frame.
    volatile LONG64 reconnecting_since; // GetTickCount64, or 0 while connected.
    volatile LONG64 pool_busy;          // 1 while the encoder holds every texture.
};

class FlickHealth {
    HANDLE mapping=nullptr;
    FlickHealthData* data=nullptr;
public:
    FlickHealth()=default;
    FlickHealth(const FlickHealth&)=delete;
    FlickHealth& operator=(const FlickHealth&)=delete;
    ~FlickHealth(){if(data)UnmapViewOfFile(data);if(mapping)CloseHandle(mapping);}
    // Diagnostics only: capture still works if the record cannot be created.
    void open(){
        wchar_t name[96];swprintf(name,96,L"Local\\FLICK.Health.%lu",GetCurrentProcessId());
        mapping=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(FlickHealthData),name);
        if(mapping)data=static_cast<FlickHealthData*>(MapViewOfFile(mapping,FILE_MAP_ALL_ACCESS,0,0,sizeof(FlickHealthData)));
        if(data)InterlockedExchange64(&data->version,1);
    }
    void beat(){if(data)InterlockedIncrement64(&data->heartbeat);}
    void copied(){if(data){InterlockedExchange64(&data->last_copy,(LONG64)GetTickCount64());InterlockedIncrement64(&data->copies);}}
#ifdef FLICK_FAULT_TEST
    void skew(LONG64 ms){if(data)InterlockedExchangeAdd64(&data->last_copy,ms);}
#endif
    void busy(bool value){if(data&&data->pool_busy!=(value?1:0))InterlockedExchange64(&data->pool_busy,value?1:0);}
    void reconnecting(bool value){if(data)InterlockedExchange64(&data->reconnecting_since,value?(LONG64)GetTickCount64():0);}
};

#endif
