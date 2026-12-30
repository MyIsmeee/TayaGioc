using System.Text;
using TayaGioc.Core;

internal static class WindowsPreferenceTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var s = PreferenceSample.Create();
        var draft = new PreferenceDraft(s);
        var catalog = WindowsPreferences.Rules;
        check(catalog.Count == 12 && catalog.DistinctBy(r => r.Id).Count() == 12 &&
            catalog.GroupBy(r => r.Group).Select(g => g.Count()).SequenceEqual([5, 4, 2, 1]), "12 grouped preferences");
        check(!catalog.SelectMany(r => r.Fields).Contains("ShowSuperHidden"), "No protected OS files setting");
        check(s.Readings.All(r => !r.ProfileDiffers()), "Inverse extension flag and hidden-files encoding");
        foreach (var rule in catalog)
        {
            var reading = s.Get(rule.Id);
            check(rule.Accepts(reading.Current!, s.Schemes) && rule.Source.Length > 0 && rule.Impact.Length > 0 &&
                rule.Recovery.Length > 0 && rule.Activation.Length > 0, "Each preference has valid preview metadata");
            draft.Set(rule.Id, reading.Current);
            check(!draft.Dirty && draft.Count == 0, "Original is not a change");
            if (rule.Kind is PreferenceKind.Level or PreferenceKind.Switch)
            {
                check(rule.Accepts(new(rule.Min), s.Schemes) && rule.Accepts(new(rule.Max), s.Schemes), "Bounds inclusive");
                reject(() => draft.Set(rule.Id, new(rule.Min - 1)), "Lower bound");
                reject(() => draft.Set(rule.Id, new(rule.Max + 1)), "Upper bound");
                reject(() => draft.Set(rule.Id, new(rule.Min, 0, 0)), "No stray parameters");
            }
        }
        foreach (var bad in new PreferenceValue[] { new(0), new(1, -1, 0), new(3, 1, 2), new(1, 6, 32768),
            new(0, 0, 0, Guid.NewGuid()) })
            reject(() => draft.Set("INPUT-01", bad), "Mouse requires all three fields");
        reject(() => draft.Set("POWER-01", PreferenceValue.Power(Guid.NewGuid())), "Unknown plan GUID");
        draft.Set("INPUT-01", new(0, 0, 0));
        draft.Set("SHELL-01", new(1));
        draft.Set("POWER-01", PreferenceValue.Power(s.Schemes[1].Id));
        check(draft.Dirty && !draft.HasConflict && draft.Count == 3, "Explicit mouse zero and two other goals");
        var file = draft.Backup();
        var bytes = file.Encode();
        var archived = PreferenceBackup.Decode(bytes);
        check(archived.Targets.SequenceEqual(file.Targets) && archived.Review(s).All(r => r.Status == RecoveryStatus.Original),
            "Backup round trip with typed originals");
        check(archived.Review(s).Take(3).Select(r => r.Id).SequenceEqual(["POWER-01", "INPUT-01", "SHELL-01"]),
            "Reverse proposed order, then unchanged items");
        PreferenceSnapshot With(PreferenceReading value) =>
            s with { Readings = s.Readings.Select(item => item.Id == value.Id ? value : item).ToArray() };
        var input = s.Get("INPUT-01");
        var split = With(input with { Stored = input.Stored.Select(f => f with { Data = "0" }).ToArray() });
        check(split.Get(input.Id).ProfileDiffers() && split.Get(input.Id).ProfileValue() == new PreferenceValue(0, 0, 0) &&
            split.Get(input.Id).Current == new PreferenceValue(1, 6, 10), "Never substitute profile for session");
        check(new PreferenceDraft(split).Backup().Review(split).Single(r => r.Id == input.Id)
            .Status == RecoveryStatus.SessionMismatch, "Preserve split evidence during recovery");
        check(archived.Review(s with { FilterKeys = true }).Count(r => r.Status == RecoveryStatus.AccessibilityChanged) == 4,
            "Check accessibility context");
        var hidden = s.Get("SHELL-02");
        check((hidden with { Stored = [new("Hidden", StoredState.Dword, "1")] }).ProfileDiffers() &&
            (hidden with { Stored = [new("Hidden", StoredState.Dword, "9")] }).ProfileValue() == null,
            "Reject unknown hidden-file encoding");
        var mouse = input with { Current = new(0, 0, 0) };
        var changed = With(mouse);
        draft.Refresh(changed);
        check(draft.Conflict(input.Id) && !draft.Conflict("POWER-01") && draft.Target(input.Id) == mouse.Current,
            "Refresh preserves pending target and detects drift");
        reject(() => draft.Backup(), "No silent rebase");
        reject(() => draft.Set(input.Id, new(2, 1, 2)), "Clear conflicting goal explicitly");
        draft.Set(input.Id, null);
        check(!draft.HasConflict && draft.Count == 2, "Clear one conflict");
        reject(() => draft.Refresh(s with { Session = 7 }), "Different session");
        check(archived.Review(changed).Single(r => r.Id == input.Id).Status == RecoveryStatus.TargetOnly,
            "Target match is never proof of a write");
        check(archived.Review(With(input with { Current = new(1, 5, 8) })).Single(r => r.Id == input.Id)
            .Status == RecoveryStatus.Different, "Detect external edit");
        var noPlan = s with { Schemes = [s.Schemes[0]] };
        draft.Refresh(noPlan);
        check(draft.HasConflict && archived.Review(noPlan)[0].Status == RecoveryStatus.MissingScheme, "Missing target scheme");
        check(archived.Review(s with { Schemes = [s.Schemes[1]] })[0].Status == RecoveryStatus.MissingScheme,
            "Missing original scheme");
        check(archived.Review(s with { Build = 99999 }).All(r => r.Status == RecoveryStatus.OtherContext) &&
            archived.Review(s with { Context = PreferenceContext.Desktop }).All(r => r.Status == RecoveryStatus.OtherContext),
            "No cross-build or sample/live assumption");
        var speed = s.Get("INPUT-02");
        foreach (var state in new[] { StoredState.Empty, StoredState.Absent, StoredState.Unavailable })
        {
            var saved = With(speed with { Stored = [new("MouseSensitivity", state, state == StoredState.Empty ? "" : null)] });
            var copy = PreferenceBackup.Decode(new PreferenceDraft(saved).Backup().Encode());
            check(copy.Original.Get(speed.Id).Stored[0].State == state && copy.Review(s).Single(r => r.Id == speed.Id)
                .Status == (state == StoredState.Unavailable ? RecoveryStatus.Unknown : RecoveryStatus.StorageChanged),
                "Empty, absent and unavailable are distinct");
        }
        var missing = new PreferenceDraft(With(speed with { Current = null, Reason = "无权限" }));
        reject(() => missing.Set(speed.Id, new(7)), "No target for unknown value");
        check(missing.Backup().Review(s).Single(r => r.Id == speed.Id).Status == RecoveryStatus.Unknown,
            "No fallback for failed query");
        foreach (var bad in new[] { file with { Kind = "registry" }, file with { SchemaVersion = 2 },
            file with { Original = s with { Readings = [] } }, file with { Original = s with { Schemes = [s.Schemes[0], s.Schemes[0]] } },
            file with { Original = With(input with { Stored = [] }) }, file with { Original = With(input with { Current = null }) },
            file with { Original = With(speed with { Stored = [new("other", StoredState.Text, "10")] }) },
            file with { Original = With(speed with { Stored = [new("MouseSensitivity", StoredState.Text, "injected")] }) },
            file with { Targets = [file.Targets[0], file.Targets[0]] }, file with { Targets = [new("UI-03", new(0))] },
            file with { Targets = [new("INPUT-01", new(0))] }, file with { Targets = [new("INPUT-02", new(10))] } })
            reject(bad.Validate, "Refuse invalid backup");
        var json = Encoding.UTF8.GetString(bytes);
        foreach (string text in new[] { "{", "null", json.Insert(1, "\"schemaVersion\":1,"),
            json.Insert(1, "\"applied\":true,"), json.Insert(1, "\"command\":\"run\",") })
            reject(() => PreferenceBackup.Decode(Encoding.UTF8.GetBytes(text)), "Strict backup format");
        reject(() => PreferenceBackup.Decode(new byte[131073]), "Bounded input");
        draft.Clear();
        check(!draft.Dirty && draft.Count == 0 && draft.Snapshot == noPlan, "Reset never changes original");
    }
}
