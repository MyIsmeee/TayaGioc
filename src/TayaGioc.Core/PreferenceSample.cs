namespace TayaGioc.Core;

// Deliberately synthetic IDs. Never query the machine for sample-mode names.
public static class PreferenceSample
{
    public static PreferenceSnapshot Create()
    {
        PowerChoice[] schemes =
        [
            new(new Guid("10000000-0000-0000-0000-000000000001"), "模拟平衡"),
            new(new Guid("20000000-0000-0000-0000-000000000002"), "模拟节能")
        ];
        PreferenceValue[] values =
        [
            new(0), new(0), new(1), new(0), new(0), new(1, 6, 10),
            new(10), new(1), new(25), new(1), new(1), PreferenceValue.Power(schemes[0].Id)
        ];
        string[][] stored = [["1"], ["2"], ["1"], ["0"], ["0"], ["1", "6", "10"],
            ["10"], ["1"], ["25"], [], ["1"], []];
        var readings = WindowsPreferences.Rules.Select((rule, i) => new PreferenceReading(rule.Id, values[i], null,
            rule.Fields.Select((name, j) => new StoredField(name,
                rule.Group == PreferenceGroup.Explorer ? StoredState.Dword : StoredState.Text, stored[i][j])).ToArray()));
        return new(DateTimeOffset.UnixEpoch, 26100, 1, PreferenceContext.Sample, false, false, schemes, readings.ToArray());
    }
}
