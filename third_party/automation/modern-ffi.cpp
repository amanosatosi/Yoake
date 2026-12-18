// Yoake's registration and allocation adapter for Aegisub 3.5.1.
#include <libaegisub/lua/ffi.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#endif

namespace agi::lua {
void do_register_lib_table(lua_State *L, std::initializer_list<const char *> types) {
    lua_getglobal(L, "require");
    lua_pushliteral(L, "ffi");
    lua_call(L, 1, 1);
    for (auto type : types) {
        lua_getfield(L, -1, "cdef");
        lua_pushfstring(L, "typedef struct %s %s;", type, type);
        lua_call(L, 1, 0);
    }
    lua_getfield(L, -1, "cast");
    lua_remove(L, -2);
}

void do_register_lib_function(lua_State *L, const char *name, const char *type_name, void *func) {
    lua_pushvalue(L, -2);
    lua_pushstring(L, type_name);
    lua_pushlightuserdata(L, func);
    lua_call(L, 2, 1);
    lua_setfield(L, -2, name);
}

void *ffi_allocate(size_t size) {
#ifdef _WIN32
    // The bridge is /MT for vcpkg static dependencies. The pinned LuaJIT DLL
    // uses /MD and resolves ffi.C.free against the DLL's Universal CRT.
    using allocator = void *(__cdecl *)(size_t);
    static const auto allocate = reinterpret_cast<allocator>(
        GetProcAddress(GetModuleHandleW(L"ucrtbase.dll"), "malloc"));
    return allocate ? allocate(size) : nullptr;
#else
    return std::malloc(size);
#endif
}
}
