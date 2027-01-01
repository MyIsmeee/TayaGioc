namespace TayaGioc.Core;

[Flags]
public enum SettingFilter
{
    All = 0, Editable = 1, Observed = 2, Selected = 4, Different = 8, Pending = 16,
    Conflict = 32, ReadOnly = 64, DraftOnly = 128, Inapplicable = 256, Checklist = 512
}

public static class WindowsFilters
{
    private static readonly string DiagnosticStart = FieldInventory.Services.Single(f => f.Rule == "B062").Id;

    // A menu entry may have independent user, template and machine targets.
    // Compare each against its own evidence before combining its flags.
    public static SettingFilter Describe(WindowsMenu.Entry entry, PreferenceDraft draft)
    {
        string id = entry.Id;
        if (entry.Page.Editor != null)
        {
            var reading = draft.Snapshot.Get(id);
            var target = draft.Target(id);
            bool conflict = draft.Conflict(id);
            bool editable = reading.Current != null && !conflict &&
                (entry.Page.Editor != PreferenceGroup.Power || draft.Snapshot.Schemes.Length > 1);
            return (editable ? SettingFilter.Editable : 0) |
                (reading.Current != null ? SettingFilter.Observed : SettingFilter.Pending) |
                (target != null ? SettingFilter.Selected : 0) |
                (reading.ProfileDiffers() || target != null && reading.Current != null && target != reading.Current
                    ? SettingFilter.Different : 0) |
                (conflict ? SettingFilter.Conflict : 0);
        }

        var rule = WindowsCatalog.Rules[id];
        bool checklist = rule.TaskGroup || rule.TopicOnly;
        SettingFilter flags = rule.Restricted ? SettingFilter.ReadOnly :
            checklist ? SettingFilter.Checklist : rule.Unverified || rule.PlanOnly ? SettingFilter.DraftOnly : 0;
        void Observe(FieldReading field)
        {
            if (field.Kind == FieldKind.Dword && uint.TryParse(field.Data, out uint raw))
            {
                flags |= SettingFilter.Observed;
                bool known = id switch
                {
                    "D004" => raw <= 1,
                    "B062" => raw is 2 or 3 or 4,
                    _ => MachineEvidence.IsRecognized(id, raw)
                };
                if (known) return;
            }
            flags |= SettingFilter.Pending;
        }
        if (rule.TopicOnly || id == "D004")
            foreach (var field in draft.Catalog.Readings(id, "System"))
                if (id != "B062" || field.Id == DiagnosticStart) Observe(field);
        if (id == "B064")
            foreach (var field in draft.Catalog.Readings(id, "Current")) Observe(field);
        bool applicable = false;
        foreach (string scope in rule.Scopes)
        {
            var value = draft.Catalog.Get(id, scope);
            string? goal = draft.Catalog.Target(id, scope);
            bool conflict = goal != null && (draft.Catalog.Conflict(id, scope) ||
                (id is "D153" or "D154" && draft.DependencyConflict != null));
            if (goal != null) flags |= SettingFilter.Selected;
            if (conflict) flags |= SettingFilter.Conflict;
            if (value.Status == RuleStatus.Inapplicable) continue;
            applicable = true;
            if (!rule.Restricted && !checklist && !conflict && rule.Options(scope, draft.Snapshot.Build).Length > 0)
                flags |= SettingFilter.Editable;
            if (value.Status == RuleStatus.Matched)
            {
                flags |= SettingFilter.Observed;
                if (!checklist && goal != null && goal != value.Value) flags |= SettingFilter.Different;
            }
            if (value.Status is RuleStatus.Mixed or RuleStatus.Unknown or RuleStatus.Unset)
                flags |= SettingFilter.Pending;
        }
        return applicable ? flags : flags | SettingFilter.Inapplicable;
    }

    public static WindowsMenu.Entry[] Find(PreferenceDraft draft, string query,
        SettingFilter filter = SettingFilter.All, SettingsPage? page = null)
    {
        var entries = string.IsNullOrWhiteSpace(query) ? WindowsMenu.All : WindowsMenu.Search(query);
        return entries.Where(e => (page == null || page == e.Page) &&
            (filter == SettingFilter.All || (Describe(e, draft) & filter) != 0)).ToArray();
    }
}
