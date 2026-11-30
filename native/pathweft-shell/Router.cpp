// Native DelegateExecute boundary. No managed runtime is loaded in Shell callers.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <servprov.h>
#include <exdisp.h>
#include <shldisp.h>
#include <wrl/client.h>
#include <atomic>
#include <memory>
#include "FolderView.h"
#include "HandOffLog.h"
#include <string>

// {CF5ABF8B-73EA-4DF9-A991-C163D76FE2A2}
const CLSID CLSID_PathweftRouter={0xcf5abf8b,0x73ea,0x4df9,{0xa9,0x91,0xc1,0x63,0xd7,0x6f,0xe2,0xa2}};
const CLSID CLSID_WindowsFolderOpen={0x11dbb47c,0xa525,0x400b,{0x9e,0x80,0xa5,0x46,0x15,0xa0,0x90,0xc0}};
static HMODULE module;
static std::atomic<long> objects{0};

// Desktop application activation after Setup. Use the existing desktop's
// automation object, not a new Shell.Application hosted in Setup's context.
// Setup retains RedirectionGuard; the installed app gets the user's desktop
// launch context, exactly like opening its shortcut from Explorer.
extern "C" HRESULT __stdcall PathweftLaunchDesktop(PCWSTR file,PCWSTR arguments,PCWSTR directory,int show){
    using Microsoft::WRL::ComPtr;
    if(!file||!*file)return E_INVALIDARG;
    const HRESULT initialized=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
    if(FAILED(initialized))return initialized;
    struct Apartment {~Apartment(){CoUninitialize();}} apartment;
    ComPtr<IShellWindows> windows;
    HRESULT hr=CoCreateInstance(CLSID_ShellWindows,nullptr,CLSCTX_LOCAL_SERVER,IID_PPV_ARGS(&windows));
    if(FAILED(hr))return hr;
    VARIANT location{},empty{};location.vt=VT_I4;location.lVal=CSIDL_DESKTOP;
    long hwnd=0;ComPtr<IDispatch> dispatch;
    hr=windows->FindWindowSW(&location,&empty,SWC_DESKTOP,&hwnd,SWFO_NEEDDISPATCH,&dispatch);if(hr!=S_OK||!dispatch)return FAILED(hr)?hr:HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    ComPtr<IServiceProvider> services;hr=dispatch.As(&services);if(FAILED(hr))return hr;
    ComPtr<IShellBrowser> browser;hr=services->QueryService(SID_STopLevelBrowser,IID_PPV_ARGS(&browser));if(FAILED(hr))return hr;
    ComPtr<IShellView> view;hr=browser->QueryActiveShellView(&view);if(FAILED(hr))return hr;
    ComPtr<IDispatch> background;hr=view->GetItemObject(SVGIO_BACKGROUND,IID_PPV_ARGS(&background));if(FAILED(hr))return hr;
    ComPtr<IShellFolderViewDual> folder;hr=background.As(&folder);if(FAILED(hr))return hr;
    ComPtr<IDispatch> application;hr=folder->get_Application(&application);if(FAILED(hr))return hr;
    ComPtr<IShellDispatch2> shell;hr=application.As(&shell);if(FAILED(hr))return hr;
    BSTR target=SysAllocString(file);if(!target)return E_OUTOFMEMORY;
    VARIANT args{},dir{},verb{},visibility{};
    args.vt=dir.vt=verb.vt=VT_BSTR;visibility.vt=VT_I4;visibility.lVal=show;
    args.bstrVal=SysAllocString(arguments?arguments:L"");dir.bstrVal=SysAllocString(directory?directory:L"");verb.bstrVal=SysAllocString(L"open");
    if(!args.bstrVal||!dir.bstrVal||!verb.bstrVal)hr=E_OUTOFMEMORY;
    else hr=shell->ShellExecute(target,args,dir,verb,visibility);
    SysFreeString(target);VariantClear(&args);VariantClear(&dir);VariantClear(&verb);
    return hr;
}
static std::string Hex(HRESULT hr){char text[16];sprintf_s(text,"0x%08lX",static_cast<unsigned long>(hr));return text;}
static std::wstring Quoted(PCWSTR value){
    std::wstring result=L"\"";size_t slashes=0;
    for(auto p=value;*p;++p){
        if(*p==L'\\'){++slashes;continue;}
        result.append(slashes*(*p==L'"'?2:1),L'\\');slashes=0;
        if(*p==L'"')result+=L'\\';result+=*p;
    }
    result.append(slashes*2,L'\\');return result+L'"';
}

// Setup holds this mutex (SetupMutex in Pathweft.iss) while it replaces files.
// A Pathweft started meanwhile would run a half-installed copy and hold files
// Setup still has to replace. The integration helper waits for it to go
// (CORE-42); a handler without its helper opens folders in Windows instead.
// Setup creates it elevated; access denied still means it exists.
static bool SetupRunning(){
    HANDLE setup=OpenMutexW(SYNCHRONIZE,FALSE,L"Global\\PathweftSetup");
    if(setup){CloseHandle(setup);return true;}
    return GetLastError()==ERROR_ACCESS_DENIED;
}

// The Shell passes a DelegateExecute handler its association element (the
// registry class the verb came from) through this undocumented interface
// (declared as in ReactOS's shlobj_undoc.h). Windows' folder command reads it
// unconditionally, so a hand-off must carry it.
MIDL_INTERFACE("e157c3a1-a532-4de2-9480-1452b7426eee")
IObjectWithAssociationElement:public IUnknown{
public:
    virtual HRESULT STDMETHODCALLTYPE SetAssocElement(IUnknown* element)=0;
    virtual HRESULT STDMETHODCALLTYPE GetAssocElement(REFIID iid,void** out)=0;
};

class Router final: public IExecuteCommand, public IObjectWithSelection, public IObjectWithSite, public IInitializeCommand, public IObjectWithAssociationElement {
    std::atomic<ULONG> refs{1};
    IShellItemArray* selection=nullptr;
    IUnknown* site=nullptr;
    IPropertyBag* bag=nullptr;
    IUnknown* element=nullptr;
    std::wstring verb;
    bool initialized=false;
    DWORD keys=0;
    POINT point{};
    int show=SW_SHOWNORMAL;
    BOOL noUi=FALSE;
    std::wstring parameters, directory;
public:
    Router(){++objects;}
    ~Router(){if(selection)selection->Release();if(site)site->Release();if(bag)bag->Release();if(element)element->Release();--objects;}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** out) override {
        if(!out)return E_POINTER;*out=nullptr;
        if(iid==IID_IUnknown||iid==IID_IExecuteCommand)*out=static_cast<IExecuteCommand*>(this);
        else if(iid==IID_IObjectWithSelection)*out=static_cast<IObjectWithSelection*>(this);
        else if(iid==IID_IObjectWithSite)*out=static_cast<IObjectWithSite*>(this);
        else if(iid==IID_IInitializeCommand)*out=static_cast<IInitializeCommand*>(this);
        else if(iid==__uuidof(IObjectWithAssociationElement))*out=static_cast<IObjectWithAssociationElement*>(this);
        else return E_NOINTERFACE;
        AddRef();return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override{return ++refs;}
    ULONG STDMETHODCALLTYPE Release() override {auto left=--refs;if(!left)delete this;return left;}
    HRESULT STDMETHODCALLTYPE SetKeyState(DWORD value) override{keys=value;return S_OK;}
    HRESULT STDMETHODCALLTYPE SetParameters(LPCWSTR value) override{parameters=value?value:L"";return S_OK;}
    HRESULT STDMETHODCALLTYPE SetPosition(POINT value) override{point=value;return S_OK;}
    HRESULT STDMETHODCALLTYPE SetShowWindow(int value) override{show=value;return S_OK;}
    HRESULT STDMETHODCALLTYPE SetNoShowUI(BOOL value) override{noUi=value;return S_OK;}
    HRESULT STDMETHODCALLTYPE SetDirectory(LPCWSTR value) override{directory=value?value:L"";return S_OK;}
    HRESULT STDMETHODCALLTYPE SetSelection(IShellItemArray* value) override{
        if(value)value->AddRef();if(selection)selection->Release();selection=value;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSelection(REFIID iid,void** out) override{
        if(!out)return E_POINTER;*out=nullptr;return selection?selection->QueryInterface(iid,out):E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* value) override{
        if(value)value->AddRef();if(site)site->Release();site=value;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID iid,void** out) override{
        if(!out)return E_POINTER;*out=nullptr;return site?site->QueryInterface(iid,out):E_FAIL;
    }
    // Windows' own folder command is initialized exactly as the Shell
    // initialized this handler: same verb, property bag and association element.
    HRESULT STDMETHODCALLTYPE Initialize(LPCWSTR name,IPropertyBag* value) override{
        verb=name?name:L"";initialized=true;
        if(value)value->AddRef();if(bag)bag->Release();bag=value;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetAssocElement(IUnknown* value) override{
        if(value)value->AddRef();if(element)element->Release();element=value;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetAssocElement(REFIID iid,void** out) override{
        if(!out)return E_POINTER;*out=nullptr;return element?element->QueryInterface(iid,out):E_FAIL;
    }
    HRESULT WindowsOpen() {
        // Without the Shell's association element Windows' command would read
        // a null pointer in the caller's process (it crashed JDownloader).
        if(!element)return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
        IExecuteCommand* command=nullptr;
        HRESULT hr=CoCreateInstance(CLSID_WindowsFolderOpen,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&command));
        if(FAILED(hr))return hr;
        IObjectWithAssociationElement* associated=nullptr;
        hr=command->QueryInterface(IID_PPV_ARGS(&associated));
        if(SUCCEEDED(hr)){hr=associated->SetAssocElement(element);associated->Release();}
        IInitializeCommand* initialize=nullptr;
        if(SUCCEEDED(hr)&&initialized&&SUCCEEDED(command->QueryInterface(IID_PPV_ARGS(&initialize)))){
            hr=initialize->Initialize(verb.c_str(),bag);initialize->Release();
        }
        if(FAILED(hr)){command->Release();return hr;}
        IObjectWithSelection* selected=nullptr;
        hr=command->QueryInterface(IID_PPV_ARGS(&selected));
        if(SUCCEEDED(hr)){hr=selected->SetSelection(selection);selected->Release();}
        IObjectWithSite* withSite=nullptr;
        if(SUCCEEDED(hr)&&site&&SUCCEEDED(command->QueryInterface(IID_PPV_ARGS(&withSite)))){
            hr=withSite->SetSite(site);withSite->Release();
        }
        if(SUCCEEDED(hr))hr=command->SetKeyState(keys);
        if(SUCCEEDED(hr))hr=command->SetParameters(parameters.c_str());
        if(SUCCEEDED(hr))hr=command->SetPosition(point);
        if(SUCCEEDED(hr))hr=command->SetShowWindow(show);
        if(SUCCEEDED(hr))hr=command->SetNoShowUI(noUi);
        if(SUCCEEDED(hr))hr=command->SetDirectory(directory.c_str());
        if(SUCCEEDED(hr))hr=command->Execute();
        command->Release();return hr;
    }
    HRESULT STDMETHODCALLTYPE Execute() override {
        const std::string caller=" in "+PathweftProcessName();
        if(!selection){PathweftLog("handler: no selection"+caller);return E_UNEXPECTED;}
        DWORD count=0;HRESULT hr=selection->GetCount(&count);
        if(FAILED(hr)||count==0){PathweftLog("handler: empty selection"+caller);return FAILED(hr)?hr:E_INVALIDARG;}
        // The browser site, rather than the verb name, identifies in-place
        // navigation. BrowseObject cannot recursively resolve the open verb.
        IShellBrowser* browser=nullptr;
        if(site){
            hr=site->QueryInterface(IID_PPV_ARGS(&browser));
            if(FAILED(hr))hr=IUnknown_QueryService(site,SID_STopLevelBrowser,IID_PPV_ARGS(&browser));
        }
        if(browser){
            if(count!=1){browser->Release();PathweftLog("handler: several folders in a browser window, to Windows"+caller);return WindowsOpen();}
            IShellItem* item=nullptr;hr=selection->GetItemAt(0,&item);
            PIDLIST_ABSOLUTE pidl=nullptr;
            if(SUCCEEDED(hr)){hr=SHGetIDListFromObject(item,&pidl);item->Release();}
            if(SUCCEEDED(hr)){hr=browser->BrowseObject(pidl,SBSP_SAMEBROWSER|SBSP_ABSOLUTE);CoTaskMemFree(pidl);}
            browser->Release();
            PathweftLog("handler: navigated in place"+caller+(FAILED(hr)?" failed "+Hex(hr):std::string()));
            return hr;
        }
        // CORE-42: Windows' registration names the copy in services\integration, beside the integration helper. A
        // copy without the helper (Pathweft's own, still named by a registration written before 1.1.125) starts
        // Pathweft directly, as before.
        wchar_t filename[32768];DWORD length=GetModuleFileNameW(module,filename,32768);
        if(!length||length>=32768)return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        std::wstring folder(filename,length);folder.resize(folder.find_last_of(L"\\/"));
        std::wstring executable=folder+L"\\pathweft-integration.exe";
        const bool helper=GetFileAttributesW(executable.c_str())!=INVALID_FILE_ATTRIBUTES;
        if(!helper){
            if(SetupRunning()){PathweftLog("handler: Setup is running and there is no integration helper, to Windows"+caller);return WindowsOpen();}
            executable=folder+L"\\Pathweft.exe";
        }
        PathweftLog("handler: "+std::to_string(count)+(count==1?" item":" items")+caller);
        for(DWORD i=0;i<count;++i){
            IShellItem* item=nullptr;hr=selection->GetItemAt(i,&item);
            if(FAILED(hr))return hr;
            SFGAOF attrs=0;hr=item->GetAttributes(SFGAO_FILESYSTEM|SFGAO_FOLDER,&attrs);
            PWSTR path=nullptr;
            if(SUCCEEDED(hr)&&(attrs&(SFGAO_FILESYSTEM|SFGAO_FOLDER))==(SFGAO_FILESYSTEM|SFGAO_FOLDER))
                hr=item->GetDisplayName(SIGDN_FILESYSPATH,&path);
            else hr=E_INVALIDARG;
            item->Release();
            if(FAILED(hr)){PathweftLog("handler: not a folder on disk, to Windows"+caller);return WindowsOpen();} // virtual locations stay native
            std::wstring args=Quoted(executable.c_str())+L" "+Quoted(path);
            CoTaskMemFree(path);
            STARTUPINFOW startup{sizeof(startup)};startup.dwFlags=STARTF_USESHOWWINDOW;startup.wShowWindow=static_cast<WORD>(show);
            PROCESS_INFORMATION child{};
            if(!CreateProcessW(executable.c_str(),args.data(),nullptr,nullptr,FALSE,0,nullptr,nullptr,&startup,&child)){
                const DWORD error=GetLastError();
                PathweftLog(std::string("handler: ")+(helper?"the integration helper":"Pathweft")+" could not start, error "+std::to_string(error)+caller);
                return HRESULT_FROM_WIN32(error);
            }
            // The caller's right to bring a window forward passes on to what it starts.
            AllowSetForegroundWindow(child.dwProcessId);
            PathweftLog(std::string("handler: started ")+(helper?"the integration helper":"Pathweft")+" pid="+std::to_string(child.dwProcessId)+caller);
            CloseHandle(child.hThread);CloseHandle(child.hProcess);
        }
        return S_OK;
    }
};

class Factory final:public IClassFactory {
    std::atomic<ULONG> refs{1};
public:
    Factory(){++objects;}~Factory(){--objects;}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** out) override{
        if(!out)return E_POINTER;*out=nullptr;
        if(iid!=IID_IUnknown&&iid!=IID_IClassFactory)return E_NOINTERFACE;
        *out=static_cast<IClassFactory*>(this);AddRef();return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override{return ++refs;}
    ULONG STDMETHODCALLTYPE Release() override{auto left=--refs;if(!left)delete this;return left;}
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer,REFIID iid,void** out) override{
        if(outer)return CLASS_E_NOAGGREGATION;
        auto router=new(std::nothrow) Router();if(!router)return E_OUTOFMEMORY;
        auto hr=router->QueryInterface(iid,out);router->Release();return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override{objects+=lock?1:-1;return S_OK;}
};
extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid,REFIID iid,void** out){
    if(clsid!=CLSID_PathweftRouter)return CLASS_E_CLASSNOTAVAILABLE;
    auto factory=new(std::nothrow) Factory();if(!factory)return E_OUTOFMEMORY;
    auto hr=factory->QueryInterface(iid,out);factory->Release();return hr;
}
extern "C" HRESULT __stdcall DllCanUnloadNow(){return objects==0?S_OK:S_FALSE;}
BOOL WINAPI DllMain(HINSTANCE instance,DWORD reason,LPVOID){if(reason==DLL_PROCESS_ATTACH){module=instance;DisableThreadLibraryCalls(instance);}return TRUE;}
