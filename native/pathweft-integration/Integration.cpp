// CORE-42: the integration helper, pathweft-integration.exe in {app}\services\integration. Windows' folder handler
// beside it starts it for every folder opened outside a browser window. It does not change with Pathweft, so an
// update never replaces what Windows calls. It writes a line to handoff.log, waits while Setup installs an update
// (Pathweft is being replaced), and starts Pathweft with the folder; Pathweft hands it to its running window. If
// Pathweft cannot start, the folder opens in Windows' explorer, so an opening never ends in nothing.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>
#include "../pathweft-shell/HandOffLog.h"

static std::wstring Quoted(const std::wstring& value){
    std::wstring result=L"\"";size_t slashes=0;
    for(wchar_t c:value){
        if(c==L'\\'){++slashes;continue;}
        result.append(slashes*(c==L'"'?2:1),L'\\');slashes=0;
        if(c==L'"')result+=L'\\';result+=c;
    }
    result.append(slashes*2,L'\\');return result+L'"';
}

// Setup holds Global\PathweftSetup (SetupMutex in Pathweft.iss) while it replaces files; created elevated, so
// access denied still means it exists.
static bool SetupRunning(){
    HANDLE setup=OpenMutexW(SYNCHRONIZE,FALSE,L"Global\\PathweftSetup");
    if(setup){CloseHandle(setup);return true;}
    return GetLastError()==ERROR_ACCESS_DENIED;
}

static bool Start(const std::wstring& executable,const std::wstring& folder,int show,DWORD& error){
    std::wstring line=Quoted(executable)+L" "+Quoted(folder);
    STARTUPINFOW startup{sizeof(startup)};startup.dwFlags=STARTF_USESHOWWINDOW;startup.wShowWindow=static_cast<WORD>(show);
    PROCESS_INFORMATION child{};
    if(!CreateProcessW(executable.c_str(),line.data(),nullptr,nullptr,FALSE,0,nullptr,nullptr,&startup,&child)){error=GetLastError();return false;}
    AllowSetForegroundWindow(child.dwProcessId);
    CloseHandle(child.hThread);CloseHandle(child.hProcess);return true;
}

int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR,int show){
    int count=0;LPWSTR* args=CommandLineToArgvW(GetCommandLineW(),&count);
    if(!args||count!=2){if(args)LocalFree(args);PathweftLog("integration: started without one folder");return 1;}
    const std::wstring folder=args[1];LocalFree(args);
    PathweftLog("integration: received a folder");
    // An update replaces Pathweft meanwhile: wait for it (at most 10 minutes) rather than hand the folder elsewhere.
    if(SetupRunning()){
        PathweftLog("integration: Setup is installing an update; waiting");
        const ULONGLONG start=GetTickCount64();
        while(SetupRunning()&&GetTickCount64()-start<10*60*1000)Sleep(250);
        PathweftLog(std::string("integration: ")+(SetupRunning()?"Setup still running after 10 minutes; starting Pathweft anyway":"Setup finished")+" after "+std::to_string((GetTickCount64()-start)/1000)+" s");
    }
    // {app}\services\integration\ -> {app}\Pathweft.exe
    wchar_t path[32768];DWORD length=GetModuleFileNameW(nullptr,path,32768);
    if(!length||length>=32768){PathweftLog("integration: own location unreadable");return 2;}
    std::wstring app(path,length);
    for(int up=0;up<3;++up)app.resize(app.find_last_of(L"\\/"));
    DWORD error=0;
    if(Start(app+L"\\Pathweft.exe",folder,show,error)){PathweftLog("integration: started Pathweft");return 0;}
    PathweftLog("integration: Pathweft could not start, error "+std::to_string(error)+"; opening in Windows' explorer");
    wchar_t windows[MAX_PATH];UINT size=GetWindowsDirectoryW(windows,MAX_PATH);
    if(!size||size>=MAX_PATH){PathweftLog("integration: Windows folder unreadable");return 3;}
    if(Start(std::wstring(windows,size)+L"\\explorer.exe",folder,show,error))return 0;
    PathweftLog("integration: explorer could not start, error "+std::to_string(error));
    return 4;
}
