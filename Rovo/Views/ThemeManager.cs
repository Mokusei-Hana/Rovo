using System.Collections.Generic;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Rovo.Views;

// Owns which colour-token dictionary is active. Only presentation state lives here;
// the view model and the copy pipeline are unaware of the theme.
internal static class ThemeManager
{
    private const string LightTokensFile = "Tokens.Light.xaml";
    private const string DarkTokensFile = "Tokens.Dark.xaml";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsDark { get; private set; }

    // Raised on the UI thread after the active theme was (re)evaluated.
    public static event Action? Changed;

    public static void Initialize() => Apply(IsSystemDark());

    // Called when the shell reports a change to the immersive colour set.
    public static void Refresh() => Apply(IsSystemDark());

    private static void Apply(bool dark)
    {
        if (Application.Current is not { } application) return;
        IsDark = dark;

        var dictionaries = application.Resources.MergedDictionaries;
        var wanted = dark ? DarkTokensFile : LightTokensFile;
        var slot = FindTokenSlot(dictionaries);

        if (slot < 0)
            dictionaries.Add(Load(wanted));
        else if (!HasSource(dictionaries[slot], wanted))
            dictionaries[slot] = Load(wanted); // swaps every DynamicResource lookup at once

        Changed?.Invoke();
    }

    private static int FindTokenSlot(IList<ResourceDictionary> dictionaries)
    {
        for (var i = 0; i < dictionaries.Count; i++)
        {
            var source = dictionaries[i].Source?.OriginalString;
            if (source is not null && (HasSource(source, LightTokensFile) || HasSource(source, DarkTokensFile)))
                return i;
        }
        return -1;
    }

    private static bool HasSource(ResourceDictionary dictionary, string file) =>
        dictionary.Source?.OriginalString is { } source && HasSource(source, file);

    // Compared by file name rather than full pack URI: App.xaml merges the light tokens
    // by relative path, so the common light path then needs no dictionary reload at all.
    private static bool HasSource(string source, string file) =>
        source.EndsWith(file, StringComparison.OrdinalIgnoreCase);

    private static ResourceDictionary Load(string file) =>
        new() { Source = new Uri($"pack://application:,,,/Assets/Theme/{file}", UriKind.Absolute) };

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            // AppsUseLightTheme is 0 for dark and 1 for light; absent on older Windows.
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
