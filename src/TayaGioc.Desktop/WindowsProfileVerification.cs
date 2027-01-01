using System.IO;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private async Task VerifyProfilesAsync(string folder, Action<string, bool> draw)
    {
        static void Tap(UIElement element) => element.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string a = Path.Combine(folder, "A" + ProfileExtension);
        string b = Path.Combine(folder, "B" + ProfileExtension);
        string backup = Path.Combine(folder, "原值.winplan.json");
        var original = Draft;
        try
        {
            _draft = new(Data);
            SelectView(View.Preview);
            Tap(NewProfile);
            ProfileName.Text = "桌面与输入";
            Draft.Set("INPUT-02", new(12));
            Draft.Catalog.Select("D006", "Default", "从不合并");
            Draft.Catalog.Select("B006", "Current", "开启");
            await WriteProfileAsync(a, false);
            if (ProfileModified || _profilePath != a || Draft.Count != 3)
                throw new InvalidDataException("目标方案保存失败。" + Message.Text);
            ProfileName.Text = " ";
            if (!ProfileModified || SaveProfile.IsEnabled) throw new InvalidDataException("空名称允许保存。");
            ProfileName.Text = "桌面与输入";
            if (ProfileModified) throw new InvalidDataException("还原名称后仍标记修改。");
            Tap(CopyProfile);
            if (!ProfileModified || _profilePath != null || _comparison?.Count != 3 || Draft.Count != 3)
                throw new InvalidDataException("方案副本覆盖了原始信息。");
            ProfileName.Text = "游戏模式";
            Draft.Set("INPUT-02", new(15));
            Draft.Catalog.Select("D006", "Default", null);
            Draft.Catalog.Select("B147", "Current", "加入核对");
            await SaveAsync(backup);
            if (!ProfileModified) throw new InvalidDataException("备份掩盖了未保存的方案。");
            await WriteProfileAsync(b, false);
            Tap(Reset);
            Tap(NewProfile);
            if (Draft.Count != 0 || _profilePath != null || _comparison != null)
                throw new InvalidDataException("新建方案残留旧目标。");
            await ReadProfileAsync(b, false);
            if (ProfileModified || _profilePath != b || Draft.Count != 3 || _comparison != null)
                throw new InvalidDataException("空白页未打开完整方案。" + Message.Text);
            ProfileName.Text = "游戏与输入";
            await WriteProfileAsync(b, true);
            if (WindowsProfile.Read(b).Name != ProfileName.Text || ProfileModified)
                throw new InvalidDataException("保存未写入新的方案名。");
            await ReadProfileAsync(a, false);
            if (_comparison?.Count != 3 || _profilePath != b || Draft.Target("INPUT-02")?.Number != 15 ||
                !MergeProfile.IsEnabled || !AdoptProfile.IsEnabled || ReviewList.Items.Count != 4)
                throw new InvalidDataException("打开方案时未保留已有候选。");
            await ReadProfileAsync(a, true);
            draw("windows-profile-compare", false);
            draw("windows-profile-compact", true);
            Tap(ShowAll);
            draw("windows-profile-summary", true);
            Tap(ShowAll);
            var reference = _comparison;
            await ReadProfileAsync(backup, false);
            if (_comparison != reference || _profilePath != b || ProfileModified || !Message.Text.Contains("未完成"))
                throw new InvalidDataException("误开备份改变了方案或对照。");
            draw("windows-profile-rejected", true);
            Tap(ReviewRow(1).Children[5]);
            if (!ProfileModified || Draft.Count != 4 || MergeProfile.IsEnabled)
                throw new InvalidDataException("选入单项目标失败。");
            Draft.Catalog.Select("D006", "Default", null);
            Render();
            if (ProfileModified) throw new InvalidDataException("还原整组候选仍标记未保存。");
            Tap(MergeProfile);
            if (Draft.Count != 4 || Draft.Target("INPUT-02")?.Number != 15)
                throw new InvalidDataException("补入缺项覆盖已有候选。");
            Tap(Reset);
            draw("windows-profile-edited", true);
        }
        finally
        {
            _draft = original;
            _profile = null;
            _profilePath = null;
            _newProfile = false;
            ProfileName.Text = Untitled;
            EndComparison();
            Notice("");
            File.Delete(a);
            File.Delete(b);
            File.Delete(backup);
        }
    }
}
