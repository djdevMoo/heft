using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Heft;

public partial class App : Application
{
    public static Brush[] Cats = new Brush[7];
    public static event Action? ThemeChanged;
    ResourceDictionary? theme; bool dark;

    protected override void OnStartup(StartupEventArgs e)
    {
        ApplyTheme(IsDark());
        SystemEvents.UserPreferenceChanged += (_, a) =>
        {
            if (a.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => { if (IsDark() != dark) ApplyTheme(IsDark()); });
        };
        DispatcherUnhandledException += (_, a) =>
        {
            a.Handled = true;
            MessageBox.Show("Something went wrong, but no files were changed by this error.\n\n" + a.Exception.Message, "Heft", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        base.OnStartup(e);
    }

    static bool IsDark() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    void ApplyTheme(bool toDark)
    {
        dark = toDark;
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (theme != null) Resources.MergedDictionaries.Remove(theme);
        theme = new ResourceDictionary { Source = new Uri($"/Heft;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        Resources.MergedDictionaries.Add(theme);
        for (int i = 0; i < 7; i++) Cats[i] = (Brush)theme["Cat" + i];
        ThemeChanged?.Invoke();
    }
}
