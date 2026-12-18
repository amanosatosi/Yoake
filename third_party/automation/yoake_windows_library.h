/* Included only at the Windows library load sites in the pinned LuaJIT. */
#ifndef YOAKE_WINDOWS_LIBRARY_H
#define YOAKE_WINDOWS_LIBRARY_H

static HMODULE yoake_load_utf8_library(const char *path)
{
    wchar_t *wide;
    HMODULE result;
    DWORD flags = LOAD_LIBRARY_SEARCH_SYSTEM32;
    DWORD error;
    int length = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, NULL, 0);
    if (!length) return NULL;
    wide = HeapAlloc(GetProcessHeap(), 0, (size_t)length * sizeof(*wide));
    if (!wide) {
        SetLastError(ERROR_NOT_ENOUGH_MEMORY);
        return NULL;
    }
    if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, wide, length)) {
        /* Fully qualified paths are provided by the host resolver. Their
           dependencies may be beside the DLL or in Yoake's native directory. */
        if ((length > 3 && wide[1] == L':') ||
            (length > 2 && wide[0] == L'\\' && wide[1] == L'\\'))
            flags |= LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS;
        result = LoadLibraryExW(wide, NULL, flags);
    } else result = NULL;
    error = GetLastError();
    HeapFree(GetProcessHeap(), 0, wide);
    SetLastError(error);
    return result;
}

#endif
