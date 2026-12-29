using System.Text.Json;
using TayaGioc.Core;

internal static class DisplayTests
{
    public static void Run(Action<bool, string> check)
    {
        var path = Path.Combine(Path.GetTempPath(), $"TayaGioc-{Guid.NewGuid():N}.local.json");
        try
        {
            check(DisplayPreferences.Read(path).IntervalSeconds == 1, "Missing display settings");
            var prefs = new DisplayPreferences { Theme = "system", AnimationFps = 0, Compact = true,
                WindowSeconds = 350, IntervalSeconds = 2, Favorites = ["CpuPercent", "G0_Core8_LoadPercent", "CpuPercent"] };
            prefs.Write(path);
            var restored = DisplayPreferences.Read(path);
            check(restored is { Theme: "system", AnimationFps: 0, Compact: true, WindowSeconds: 350, IntervalSeconds: 2 }
                && restored.Favorites is ["CpuPercent", "G0_Core8_LoadPercent"], "Save and deduplicate display options");
            (prefs with { Theme = "light", AnimationFps = 60, HideDevices = true }).Write(path);
            check(DisplayPreferences.Read(path) is { Theme: "light", AnimationFps: 60, HideDevices: true }, "Replace display preferences");
            var bad = DisplayPreferences.Parse("""{"WindowSeconds":0,"IntervalSeconds":999,"Theme":"bad","AnimationFps":500,"Favorites":[null,"/path","A.A","CpuPercent"]}"""u8);
            check(bad is { Theme: "dark", AnimationFps: 30, IntervalSeconds: 1, WindowSeconds: 60 }
                && bad.Favorites is ["CpuPercent"], "Sanitize visual options");
            foreach (var json in new[] { "{}", "{\"Version\":3}", "{\"Theme\":null}", "{\"Extra\":true}",
                "{\"WindowSeconds\":60,\"WindowSeconds\":20}", "{", new string(' ', 65_537) })
            {
                if (json == "{}") { check(DisplayPreferences.Parse("{}"u8).WindowSeconds == 60, "Preference defaults"); continue; }
                try { DisplayPreferences.Parse(System.Text.Encoding.UTF8.GetBytes(json)); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { check(true, "Reject invalid settings"); continue; }
                throw new InvalidOperationException("Invalid preferences were accepted.");
            }
        }
        finally { File.Delete(path); }
    }
}
