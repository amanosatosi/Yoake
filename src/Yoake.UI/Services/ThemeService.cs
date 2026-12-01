using Avalonia;
using Avalonia.Styling;
using Avalonia.Controls;
using Avalonia.Media;
using Yoake.Core.Settings;

namespace Yoake.UI.Services;

public interface IThemeService
{
    ThemePreference Current { get; }
    void Apply(ThemePreference preference);
    ThemePreference Next();
}

public sealed class ThemeService : IThemeService
{
    private readonly Dictionary<(bool Dark, string Key), Color> _colorDefaults = [];
    public ThemePreference Current { get; private set; } = ThemePreference.System;

    public void LoadVisualPalette(string profileDirectory,Action<string>? warning=null)
    {
        if(Application.Current is not {} app)return;
        var palettes=VisualPaletteFile.Load(profileDirectory,warning);
        ApplyPalette(ThemeVariant.Light,palettes.Light);
        ApplyPalette(ThemeVariant.Dark,palettes.Dark);
        void ApplyPalette(ThemeVariant variant,VisualPalette palette)
        {
            if(!app.Resources.ThemeDictionaries.TryGetValue(variant,out var provider)||provider is not IResourceDictionary resources)return;
            resources["VisualToolPrimaryBrush"]=new SolidColorBrush(Color.Parse(palette.Primary));
            resources["VisualToolDetailBrush"]=new SolidColorBrush(Color.Parse(palette.Detail));
            resources["VisualToolWarningBrush"]=new SolidColorBrush(Color.Parse(palette.Warning));
        }
    }

    internal Color DefaultColor(ThemeColorRole role, bool dark)
    {
        if (_colorDefaults.TryGetValue((dark, role.Key), out var color)) return color;
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (Application.Current?.Resources.ThemeDictionaries.TryGetValue(variant, out var provider) == true &&
            provider is IResourceDictionary resources && resources.TryGetValue(role.Key, out var resource) && resource is ISolidColorBrush brush)
            color = brush.Color;
        else color = ThemeColorCatalog.FallbackColor(role);
        _colorDefaults[(dark, role.Key)] = color;
        return color;
    }

    public void ApplyColors(ThemeColorPreference[]? overrides)
    {
        if (Application.Current is not { } app) return;
        foreach (var dark in new[] { false, true })
        {
            var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            if (!app.Resources.ThemeDictionaries.TryGetValue(variant, out var provider) || provider is not IResourceDictionary resources) continue;
            foreach (var role in ThemeColorCatalog.Roles)
            {
                var color = DefaultColor(role, dark);
                if (overrides?.FirstOrDefault(item => item?.IsValid == true && item.Key == role.Key && item.Dark == dark) is { } item)
                    color = Color.Parse(item.Color);
                if (resources.TryGetValue(role.Key, out var current) && current is ISolidColorBrush brush && brush.Color == color) continue;
                resources[role.Key] = new SolidColorBrush(color);
            }
        }
    }

    public void Apply(ThemePreference preference)
    {
        Current = preference;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = preference switch
            {
                ThemePreference.Light => ThemeVariant.Light,
                ThemePreference.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    public ThemePreference Next()
    {
        var next = Current switch
        {
            ThemePreference.System => ThemePreference.Dark,
            ThemePreference.Dark => ThemePreference.Light,
            _ => ThemePreference.System,
        };
        Apply(next);
        return next;
    }
}
