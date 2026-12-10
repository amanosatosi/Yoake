// Yoake adapter for the Aegisub 3.5.1 aegisub.__lfs_impl FFI contract.
#include <libaegisub/lua/ffi.h>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string_view>

namespace fs = std::filesystem;
using agi::lua::strndup;

namespace {
struct DirectoryIterator {
    fs::directory_iterator entry;
    explicit DirectoryIterator(const fs::path& path) : entry(path) {}
};
}

namespace agi { AGI_DEFINE_TYPE_NAME(DirectoryIterator); }

namespace {
template<class Operation>
auto guard(char **error, Operation operation) -> decltype(operation()) {
    try { return operation(); }
    catch (const std::exception &exception) { *error = strndup(std::string_view(exception.what())); }
    catch (...) { *error = strndup(std::string_view("Unexpected filesystem error")); }
    return {};
}

bool change_directory(const char *path, char **error) {
    return guard(error, [&] { fs::current_path(fs::u8path(path)); return true; });
}

char *current_directory(char **error) {
    return guard(error, [] { return strndup(fs::current_path().u8string()); });
}

bool create_directory(const char *path, char **error) {
    return guard(error, [&] { fs::create_directories(fs::u8path(path)); return true; });
}

bool remove_directory(const char *path, char **error) {
    return guard(error, [&] {
        auto directory = fs::u8path(path);
        if (!fs::is_directory(directory)) throw std::runtime_error("Not a directory");
        return fs::remove(directory);
    });
}

bool touch(const char *path, char **error) {
    return guard(error, [&] {
        auto file = fs::u8path(path);
        if (!fs::exists(file) && !std::ofstream(file, std::ios::app)) throw std::runtime_error("Could not create file");
        fs::last_write_time(file, fs::file_time_type::clock::now());
        return true;
    });
}

const char *mode(const char *path, char **error) {
    return guard(error, [&]() -> const char * {
        switch (fs::status(fs::u8path(path)).type()) {
            case fs::file_type::not_found: return nullptr;
            case fs::file_type::regular: return "file";
            case fs::file_type::directory: return "directory";
            case fs::file_type::symlink: return "link";
            case fs::file_type::block: return "block device";
            case fs::file_type::character: return "char device";
            case fs::file_type::fifo: return "fifo";
            case fs::file_type::socket: return "socket";
            default: return "other";
        }
    });
}

long long modified_time(const char *path, char **error) {
    return guard(error, [&] {
        auto time = fs::last_write_time(fs::u8path(path)) - fs::file_time_type::clock::now() +
            std::chrono::system_clock::now();
        return static_cast<long long>(std::chrono::duration_cast<std::chrono::seconds>(time.time_since_epoch()).count());
    });
}

unsigned long long size(const char *path, char **error) {
    return guard(error, [&] {
        auto file = fs::u8path(path);
        return fs::is_directory(file) ? 0ULL : static_cast<unsigned long long>(fs::file_size(file));
    });
}

DirectoryIterator *open_directory(const char *path, char **error) {
    return guard(error, [&] { return new DirectoryIterator(fs::u8path(path)); });
}

char *next_entry(DirectoryIterator &iterator, char **error) {
    return guard(error, [&]() -> char * {
        if (iterator.entry == fs::directory_iterator()) return nullptr;
        auto name = iterator.entry->path().filename().u8string();
        ++iterator.entry;
        return strndup(name);
    });
}

void close_directory(DirectoryIterator &iterator, char **) { iterator.entry = {}; }
void free_directory(DirectoryIterator *iterator, char **) { delete iterator; }
}

extern "C" int luaopen_lfs_impl(lua_State *L) {
    agi::lua::register_lib_table(L, {"DirectoryIterator"},
        "chdir", change_directory, "currentdir", current_directory, "mkdir", create_directory,
        "rmdir", remove_directory, "touch", touch, "get_mtime", modified_time, "get_mode", mode,
        "get_size", size, "dir_new", open_directory, "dir_free", free_directory,
        "dir_next", next_entry, "dir_close", close_directory);
    return 1;
}
