using System.Text.Json;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Security;
using NetEngineerPro.UI.Localization;

namespace NetEngineerPro.UI;

/// <summary>Application-wide state: services, current project, signed-in user, preferences.</summary>
public static class AppHost
{
    public static IServiceProvider Services { get; set; } = null!;
    public static T Get<T>() where T : notnull => Services.GetRequiredService<T>();
    public static INetworkStore Store => Get<INetworkStore>();
    public static WindowsCurrentUser User { get; set; } = new("unknown", UserRole.ReadOnlyViewer);
    public static NetworkProject? Project { get; private set; }
    public static event Action? ProjectChanged;
    public static bool Dark { get; private set; }
    public static bool Smoke { get; set; }

    public static async Task SwitchProjectAsync(NetworkProject? p)
    {
        Project = p;
        if (p != null) await Store.SetSettingAsync($"ui:lastProject:{User.Account}", p.Id.ToString());
        ProjectChanged?.Invoke();
    }

    public sealed class Preferences
    {
        public string Language { get; set; } = "en";
        public bool Dark { get; set; }
        public bool SidebarCollapsed { get; set; }
    }

    public static async Task<Preferences> LoadPreferencesAsync()
    {
        var json = await Store.GetSettingAsync($"ui:prefs:{User.Account}");
        return string.IsNullOrEmpty(json) ? new Preferences() : JsonSerializer.Deserialize<Preferences>(json) ?? new();
    }

    public static Task SavePreferencesAsync(Preferences p) => Store.SetSettingAsync($"ui:prefs:{User.Account}", JsonSerializer.Serialize(p));

    public static void ApplyTheme(bool dark)
    {
        Dark = dark;
        var dicts = Application.Current.Resources.MergedDictionaries;
        var old = dicts.FirstOrDefault(d => d.Source?.OriginalString.Contains("Themes/Light") == true || d.Source?.OriginalString.Contains("Themes/Dark") == true);
        var next = new ResourceDictionary { Source = new Uri(dark ? "pack://application:,,,/NetEngineerPro;component/Themes/Dark.xaml" : "pack://application:,,,/NetEngineerPro;component/Themes/Light.xaml") };
        if (old != null) dicts[dicts.IndexOf(old)] = next; else dicts.Insert(0, next);
    }

    public static bool Can(Permission p) => User.Can(p);

    public static bool RequirePermission(Permission p)
    {
        if (User.Can(p)) return true;
        var why = RolePolicy.Can(User.Role, p) ? "Switch to Change mode (top bar) to perform configuration-changing or disruptive operations." : $"Your role ({User.Role}) does not allow this operation.";
        MessageBox.Show(why, Loc.T("app"), MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }
}
