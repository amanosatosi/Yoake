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
    public async Task Clipper2IntersectsPolygonsThroughItsPublishedMoonWrapper()
    {
        var include = Path.Combine(_root, "automation-3.5-above", "include");
        var wrapper = Directory.CreateDirectory(Path.Combine(include, "clipper2")).FullName;
        var native = Directory.CreateDirectory(Path.Combine(wrapper, "clipper2")).FullName;
        var dependencies = Directory.CreateDirectory(Path.Combine(include, "requireffi")).FullName;
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        File.Copy(Path.Combine(fixtures, "clipper2", "clipper2.moon"), Path.Combine(wrapper, "clipper2.moon"));
        File.Copy(Path.Combine(fixtures, "clipper2", "clipper2.dll"), Path.Combine(native, "clipper2.dll"));
        File.Copy(Path.Combine(fixtures, "requireffi", "requireffi.moon"), Path.Combine(dependencies, "requireffi.moon"));
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(Path.Combine(_root, "config", "l0.DependencyControl.json"),
            """{"config":{"updates":{"mode":"off"}}}""");
        var path = Path.Combine(_root, "clip 日本語.lua");
        File.WriteAllText(path, """
            local clipper = require 'clipper2.clipper2'
            assert(clipper.version and #clipper.ffiversion() > 0)
            local function rectangle(left, right)
              local path = clipper.path.new()
              path:add('line', left, 0)
              path:add('line', right, 0)
              path:add('line', right, 10)
              path:add('line', left, 10)
              local paths = clipper.paths.new()
              paths:add(path)
              return paths
            end
            aegisub.register_macro('Clip two rectangles', '', function(subs, _, selected)
              local intersection = rectangle(0, 10):intersection(rectangle(5, 15), 'non_zero')
              assert(intersection:len() == 1)
              local polygon = intersection:get(1)
              assert(polygon:len() == 4)
              local min_x, max_x, min_y, max_y = math.huge, -math.huge, math.huge, -math.huge
              for i = 1, polygon:len() do
                local point = polygon:get(i)
                min_x, max_x = math.min(min_x, point.x), math.max(max_x, point.x)
                min_y, max_y = math.min(min_y, point.y), math.max(max_y, point.y)
              end
              assert(min_x == 5 and max_x == 10 and min_y == 0 and max_y == 10)
              local line = subs[selected]
              line.text = "{\\p1}m 5 0 l 10 0 10 10 5 10"
              subs[selected] = line
            end)
            """);
        using var script = await LoadModern(path);
        var macro = Assert.Single(script.Macros);
        var document = Document();
        using var subs = new AutomationSubtitleDocument(document);
        await script.RunAsync(macro.Index, Context(subs), CancellationToken.None);
        subs.Commit(new SubtitleEditor(document), macro.Name);
        Assert.Equal(@"{\p1}m 5 0 l 10 0 10 10 5 10", Assert.Single(document.Events).Text);
    }

    [Theory]
    [InlineData("3.4.2")]
    [InlineData("3.5.1")]
    public async Task TrimHandlerPatternMatchesTheAegisubCompilerAndExecutesSubstitution(string reference)
    {
        // Keep Aegisub-Motion's with/.preCom and @tokens expression intact.
        var path = Path.Combine(_root, "TrimHandler.moon");
        var data = AppContext.BaseDirectory;
        var compilerVersion = "0.7.0";
        if (reference == "3.4.2")
        {
            compilerVersion = "0.5.0";
            data = Path.Combine(_root, "Aegisub 3.4.2 reference");
            var include = Directory.CreateDirectory(Path.Combine(data, "automation-3.5-above", "include")).FullName;
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "aegisub-3.4.2", "moonscript.lua"),
                Path.Combine(include, "moonscript.lua"));
        }
        File.WriteAllText(path, """
            class TrimHandler
              new: (command, tokens, preCom, postCom) =>
                @command = command
                @tokens = tokens
                @platform = {preCom: preCom, postCom: postCom}
              performTrim: =>
                with platform = @platform
                  .preCom .. @command\gsub( '#{(.-)}', ( token ) -> @tokens[token] ) .. .postCom
            aegisub.register_macro "Expand trim tokens", "", ->
            assert require('moonscript.version').version == '0.7.0' or require('moonscript.version').version == '0.5.0'
              tokens = {}
              tokens.input = '日本語.mkv'
              tokens.start = '12'
              trim = TrimHandler('encoder #{input} #{start}', tokens, 'prefix ', ' suffix')
              assert trim\performTrim! == 'prefix encoder 日本語.mkv 12 suffix'
            """);

        var source = File.ReadAllText(path).Replace(
            "assert require('moonscript.version').version == '0.7.0' or require('moonscript.version').version == '0.5.0'",
            $"assert require('moonscript.version').version == '{compilerVersion}'", StringComparison.Ordinal);
        File.WriteAllText(path, source);
        using (var script = await LoadReference())
        using (var subs = new AutomationSubtitleDocument(Document()))
            await script.RunAsync(Assert.Single(script.Macros).Index, Context(subs), CancellationToken.None);

        var doubleQuoted = source.Replace("'#{(.-)}'", "\"#{(.-)}\"", StringComparison.Ordinal);
        File.WriteAllText(path, doubleQuoted);
        if (reference == "3.4.2")
        {
            // MoonScript 0.5.0 treats invalid interpolation-looking text as a
            // literal; execute it and verify the token substitution result.
            using var legacy = await LoadReference();
            using var subs = new AutomationSubtitleDocument(Document());
            await legacy.RunAsync(Assert.Single(legacy.Macros).Index, Context(subs), CancellationToken.None);
        }
        else
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(async () => await LoadReference());
            Assert.Contains("parse", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Aegisub-Motion v1.1.1", error.Message, StringComparison.Ordinal);
            Assert.Equal(doubleQuoted, File.ReadAllText(path));
        }

        ValueTask<IAutomationScript> LoadReference() => _provider.LoadAsync(path, new(path, [],
            new Dictionary<string, string> { ["?data"] = data }, AutomationCompatibility.Aegisub35),
            CancellationToken.None);
    }

    private ValueTask<IAutomationScript> LoadModern(string path, params string[] includes) =>
        _provider.LoadAsync(path, new(path, includes, new Dictionary<string, string>
        {
            ["?user"] = _root, ["?data"] = AppContext.BaseDirectory, ["?temp"] = _root
        }, AutomationCompatibility.Aegisub35), CancellationToken.None);
}

