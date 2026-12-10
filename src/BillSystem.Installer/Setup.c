#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <string.h>
#include <wchar.h>

typedef BOOL (WINAPI *CreateDecompressorFn)(DWORD, const void *, HANDLE *);
typedef BOOL (WINAPI *DecompressFn)(HANDLE, LPCVOID, SIZE_T, void *, SIZE_T, SIZE_T *);
typedef BOOL (WINAPI *CloseDecompressorFn)(HANDLE);

enum { PAYLOAD_RESOURCE = 101, LZMS_ALGORITHM = 5, PATH_CAPACITY = 1024 };

static BOOL silent_requested(void)
{
    int count = 0;
    WCHAR **args = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!args) return FALSE;
    BOOL silent = FALSE;
    for (int i = 1; i < count; ++i) {
        if (_wcsicmp(args[i], L"--silent") == 0) {
            silent = TRUE;
            break;
        }
    }
    LocalFree(args);
    return silent;
}

static BOOL create_stage(WCHAR path[PATH_CAPACITY])
{
    DWORD start = GetTempPathW(PATH_CAPACITY, path);
    GUID id;
    WCHAR guid[40];
    if (!start || start >= PATH_CAPACITY || FAILED(CoCreateGuid(&id))
        || !StringFromGUID2(&id, guid, ARRAYSIZE(guid))) return FALSE;
    int len = swprintf(path + start, PATH_CAPACITY - start, L"BillSystem-Setup-%ls", guid);
    return len > 0 && CreateDirectoryW(path, NULL);
}

static BOOL write_payload(PCWSTR path, const BYTE *data, DWORD size)
{
    HANDLE file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return FALSE;
    DWORD written = 0;
    BOOL ok = WriteFile(file, data, size, &written, NULL) && written == size;
    CloseHandle(file);
    return ok;
}

static BOOL extract_payload(HINSTANCE module, PCWSTR path)
{
    HRSRC resource = FindResourceW(module, MAKEINTRESOURCEW(PAYLOAD_RESOURCE), RT_RCDATA);
    if (!resource) return FALSE;
    DWORD size = SizeofResource(module, resource);
    HGLOBAL loaded = LoadResource(module, resource);
    const BYTE *payload = loaded ? LockResource(loaded) : NULL;
    DWORD plain_size = 0;
    if (!payload || size <= sizeof(plain_size)) return FALSE;
    memcpy(&plain_size, payload, sizeof(plain_size));
    if (plain_size == 0) return FALSE;

    // Windows 10 and later provide LZMS in cabinet.dll.
    HMODULE cabinet = LoadLibraryExW(L"cabinet.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!cabinet) return FALSE;
    CreateDecompressorFn create = (CreateDecompressorFn)(void *)GetProcAddress(cabinet, "CreateDecompressor");
    DecompressFn decompress = (DecompressFn)(void *)GetProcAddress(cabinet, "Decompress");
    CloseDecompressorFn close = (CloseDecompressorFn)(void *)GetProcAddress(cabinet, "CloseDecompressor");
    HANDLE handle = NULL;
    BOOL ok = FALSE;
    if (create && decompress && close && create(LZMS_ALGORITHM, NULL, &handle)) {
        BYTE *plain = HeapAlloc(GetProcessHeap(), 0, plain_size);
        SIZE_T actual = 0;
        if (plain) {
            ok = decompress(handle, payload + sizeof(plain_size), size - sizeof(plain_size),
                            plain, plain_size, &actual)
                 && actual == plain_size && write_payload(path, plain, plain_size);
            HeapFree(GetProcessHeap(), 0, plain);
        }
        close(handle);
    }
    FreeLibrary(cabinet);
    return ok;
}

static BOOL run_installer(PCWSTR path, PCWSTR stage, PCWSTR args, DWORD *code)
{
    size_t length = wcslen(path) + wcslen(args) + ARRAYSIZE(L"\"\" --setup ");
    WCHAR *cmd = HeapAlloc(GetProcessHeap(), 0, length * sizeof(WCHAR));
    if (!cmd) return FALSE;
    STARTUPINFOW startup = {0};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process;
    BOOL started = swprintf(cmd, length, L"\"%ls\" --setup %ls", path, args) > 0
        && CreateProcessW(path, cmd, NULL, NULL, FALSE, 0, NULL, stage, &startup, &process);
    HeapFree(GetProcessHeap(), 0, cmd);
    if (!started) return FALSE;

    CloseHandle(process.hThread);
    BOOL ok = WaitForSingleObject(process.hProcess, INFINITE) == WAIT_OBJECT_0
        && GetExitCodeProcess(process.hProcess, code);
    CloseHandle(process.hProcess);
    return ok;
}

int WINAPI wWinMain(HINSTANCE module, HINSTANCE previous, LPWSTR args, int show)
{
    (void)previous;
    (void)show;
    WCHAR stage[PATH_CAPACITY];
    WCHAR app[PATH_CAPACITY + ARRAYSIZE(L"\\BillSystem.exe")];
    DWORD code = 1;
    PCWSTR error = L"无法创建临时安装目录。请检查临时目录的权限。";

    if (create_stage(stage)) {
        swprintf(app, ARRAYSIZE(app), L"%ls\\BillSystem.exe", stage);
        if (!extract_payload(module, app))
            error = L"无法解包安装文件。请检查磁盘空间，或重新下载安装包。";
        else if (!run_installer(app, stage, args, &code))
            error = L"无法启动安装向导。";
        else
            error = NULL;

        DeleteFileW(app);
        RemoveDirectoryW(stage);
    }

    if (error && !silent_requested())
        MessageBoxW(NULL, error, L"宿舍电费助手安装程序", MB_OK | MB_ICONERROR);
    return (int)code;
}
