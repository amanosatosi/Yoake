using Xunit;
using Yoake.Core.Automation;
using Yoake.Core.Subtitles;

namespace Yoake.Automation.Tests;

public sealed partial class LuaProviderTests
{
    [Fact]
    public async Task ModernRegexAndFilesystemOperateThroughTheShippedMoonModules()
    {
        var scripts = Path.Combine(_root, "automation-3.5-above", "autoload");
        Directory.CreateDirectory(scripts);
        var path = Path.Combine(scripts, "日本語 regex.lua");
        File.WriteAllText(path, """
            local re = require 'aegisub.re'
            local unicode = require 'aegisub.unicode'
            local lfs = require 'lfs'
            local lpeg = require 'lpeg'
            assert(aegisub.version.major == 3 and aegisub.version.minor == 5)
            assert(lpeg.version() == '0.10')
            local function run(subs, _, active)
              local matches = re.find('Xé É', 'é', re.ICASE)
              assert(#matches == 2 and matches[1].first == 2 and matches[1].last == 3)
              assert(re.sub('あ A a', 'a', 'B', re.ICASE) == 'あ B B')
              assert(re.sub('aé', '(é)', function(s) return '[' .. s .. ']' end) == 'a[é]')
              assert(re.sub('世界 世界', '世界', '語', 1) == '語 世界')
              assert(not pcall(re.compile, '['))
              assert(unicode.to_fold_case('Straße') == 'strasse')
              local path = aegisub.decode_path('?user/日本語 preset.txt')
              assert(lfs.touch(path))
              local attributes = assert(lfs.attributes(path))
              assert(attributes.mode == 'file' and attributes.size == 0 and attributes.modification > 0)
              local found = false
              for name in lfs.dir(aegisub.decode_path('?user')) do
                if name == '日本語 preset.txt' then found = true end
              end
              assert(found)
              collectgarbage()
              local line = subs[active]; line.text = '置換 verified'; subs[active] = line
            end
            aegisub.register_macro('Modern regex and Unicode', '', run)
            """);
        using var script = await LoadModern(path);
        var macro = Assert.Single(script.Macros);
        var document = Document();
        using var subs = new AutomationSubtitleDocument(document);
        var paths = new AutomationPathResolver(path, [], new Dictionary<string, string> { ["?user"] = _root });
        await script.RunAsync(macro.Index, new AutomationInvocation(subs, [2], 2, new Services(paths: paths)), CancellationToken.None);
        subs.Commit(new SubtitleEditor(document), macro.Name);
        Assert.Equal("置換 verified", Assert.Single(document.Events).Text);
    }

    [Fact]
    public async Task PinnedRequireffiLoadsNestedNativeLibraryFromUnicodePath()
    {
        var directory = Path.Combine(_root, "Unicode မြန်မာ native package");
        var namespaces = Path.Combine(directory, "fixture", "win");
        var module = Path.Combine(directory, "requireffi");
        Directory.CreateDirectory(namespaces);
        Directory.CreateDirectory(module);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "requireffi", "requireffi.moon"),
            Path.Combine(module, "requireffi.moon"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Path.Combine(namespaces, "version.dll"));
        var path = Path.Combine(_root, "native requireffi.lua");
        File.WriteAllText(path, """
            local ffi = require 'ffi'
            local requireffi = require 'requireffi.requireffi'
            local library, path = requireffi('fixture.win.version', false)
            assert(path:find('မြန်မာ', 1, true) and path:find('/fixture/win/version.dll', 1, true))
            assert(package.cpath:find('?.dll', 1, true) and not package.cpath:find('?.lua', 1, true))
            ffi.cdef[[uint32_t GetFileVersionInfoSizeW(const wchar_t *, uint32_t *);
                       uint32_t GetCurrentProcessId(void);]]
            local function run()
              local name = ffi.new('wchar_t[13]', { 118, 101, 114, 115, 105, 111, 110, 46, 100, 108, 108, 0 })
              assert(library.GetFileVersionInfoSizeW(name, nil) > 0)
              assert(ffi.load('fixture.win.version').GetFileVersionInfoSizeW(name, nil) > 0)
              assert(ffi.load('kernel32').GetCurrentProcessId() > 0)
            end
            aegisub.register_macro('FFI library calls', '', run)
            """);
        using var script = await LoadModern(path, directory);
        using var subs = new AutomationSubtitleDocument(Document());
        await script.RunAsync(Assert.Single(script.Macros).Index, Context(subs), CancellationToken.None);
    }

    [Fact]
    public async Task TrimHandlerPatternIsLiteralOnlyWithSingleQuotes()
    {
        // Same interpolation construct as the reported failing file. The literal
        // form comes from Aegisub-Motion ce44cf9131de649454422a35bb496e4b394dcd2b.
        var path = Path.Combine(_root, "TrimHandler.moon");
        File.WriteAllText(Path.Combine(_root, "moonscript.lua"), "error('a local compiler must not be loaded')");
        File.WriteAllText(path, """
            encode = (command, tokens) ->
              command\gsub( '#{(.-)}', ( token ) -> tokens[token] )
            aegisub.register_macro "Expand trim tokens", "", ->
              assert encode('trim #{input}', input: 'file.mkv') == 'trim file.mkv'
            """);
        using (var script = await LoadModern(path))
        using (var subs = new AutomationSubtitleDocument(Document()))
            await script.RunAsync(Assert.Single(script.Macros).Index, Context(subs), CancellationToken.None);

        var doubleQuoted = File.ReadAllText(path).Replace("'#{(.-)}'", "\"#{(.-)}\"", StringComparison.Ordinal);
        File.WriteAllText(path, doubleQuoted);
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await LoadModern(path));
        Assert.Contains("Failed to parse", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Aegisub-Motion v1.1.1", error.Message, StringComparison.Ordinal);
        Assert.Equal(doubleQuoted, File.ReadAllText(path));
    }

    private ValueTask<IAutomationScript> LoadModern(string path, params string[] includes) =>
        _provider.LoadAsync(path, new(path, includes, new Dictionary<string, string>
        {
            ["?user"] = _root, ["?data"] = AppContext.BaseDirectory, ["?temp"] = _root
        }, AutomationCompatibility.Aegisub35), CancellationToken.None);
}
