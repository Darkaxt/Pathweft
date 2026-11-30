// CORE-42: the native side of handoff.log (HandOffLog.cs writes the same lines from Pathweft). Windows' folder
// handler and the integration helper add a line for every folder they receive, so an opening that does nothing
// shows whether Windows reached Pathweft at all. Lines carry no paths. Pathweft keeps the file short (64 KB); a
// native writer only appends, and stops appending past twice that. Never fails its caller.
#pragma once
#include <windows.h>
#include <shlobj.h>
#include <cstdio>
#include <string>

// The settings folder, as DataFolder.Current resolves it: %APPDATA%\Pathweft\location.txt names it, otherwise
// %APPDATA%\Pathweft. %APPDATA% is read from the environment so a test can point it at its own scratch.
inline std::wstring PathweftSettingsFolder(){
    std::wstring roaming;
    wchar_t value[32768];DWORD length=GetEnvironmentVariableW(L"APPDATA",value,32768);
    if(length&&length<32768)roaming.assign(value,length);
    else{
        PWSTR known=nullptr;
        if(FAILED(SHGetKnownFolderPath(FOLDERID_RoamingAppData,0,nullptr,&known)))return L"";
        roaming=known;CoTaskMemFree(known);
    }
    std::wstring base=roaming+L"\\Pathweft";
    HANDLE file=CreateFileW((base+L"\\location.txt").c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
    if(file==INVALID_HANDLE_VALUE)return base;
    char bytes[8192];DWORD read=0;BOOL ok=ReadFile(file,bytes,sizeof(bytes),&read,nullptr);CloseHandle(file);
    if(!ok)return base;
    std::string text(bytes,read);
    if(text.rfind("\xEF\xBB\xBF",0)==0)text.erase(0,3);
    const char* space=" \t\r\n";
    size_t first=text.find_first_not_of(space);if(first==std::string::npos)return base;
    text=text.substr(first,text.find_last_not_of(space)-first+1);
    int count=MultiByteToWideChar(CP_UTF8,0,text.data(),static_cast<int>(text.size()),nullptr,0);
    if(count<=0)return base;
    std::wstring folder(count,L'\0');
    MultiByteToWideChar(CP_UTF8,0,text.data(),static_cast<int>(text.size()),folder.data(),count);
    return folder;
}

// The executable name of this process (explorer.exe, a browser), never its folder.
inline std::string PathweftProcessName(){
    wchar_t path[32768];DWORD length=GetModuleFileNameW(nullptr,path,32768);
    if(!length||length>=32768)return "?";
    PCWSTR name=path;for(PCWSTR p=path;*p;++p)if(*p==L'\\'||*p==L'/')name=p+1;
    int count=WideCharToMultiByte(CP_UTF8,0,name,-1,nullptr,0,nullptr,nullptr);
    if(count<=1)return "?";
    std::string text(count-1,'\0');
    WideCharToMultiByte(CP_UTF8,0,name,-1,text.data(),count,nullptr,nullptr);
    return text;
}

inline void PathweftLog(const std::string& line){
    std::wstring folder=PathweftSettingsFolder();
    if(folder.empty())return;
    std::wstring path=folder+L"\\handoff.log";
    SYSTEMTIME now;GetLocalTime(&now);
    char stamp[64];
    sprintf_s(stamp,"%04u-%02u-%02u %02u:%02u:%02u.%03u pid=%lu ",now.wYear,now.wMonth,now.wDay,now.wHour,now.wMinute,now.wSecond,now.wMilliseconds,GetCurrentProcessId());
    std::string text=stamp+line+"\r\n";
    for(int attempt=0;attempt<5;++attempt){
        HANDLE file=CreateFileW(path.c_str(),FILE_APPEND_DATA|FILE_READ_ATTRIBUTES,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr);
        if(file==INVALID_HANDLE_VALUE){
            if(GetLastError()==ERROR_SHARING_VIOLATION){Sleep(20);continue;}
            return;
        }
        LARGE_INTEGER size{};
        if(GetFileSizeEx(file,&size)&&size.QuadPart<=2*64*1024){
            DWORD written=0;WriteFile(file,text.data(),static_cast<DWORD>(text.size()),&written,nullptr);
        }
        CloseHandle(file);return;
    }
}
