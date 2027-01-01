using System.IO;
using System.Windows;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private const string ProfileExtension = ".winprofile.json";
    private const string ProfileFilter = "Windows 目标方案 (*.winprofile.json)|*.winprofile.json";
    private const string Untitled = "未命名方案";
    private WindowsProfile? _profile, _comparison;
    private string? _profilePath, _comparisonPath;
    private bool _newProfile, _profileNotice, _showBreakdown;

    // A backup records evidence. Saving it must not mark an edited, named profile clean.
    private bool ProfileModified => _profile is { } file
        ? ProfileName.Text.Trim() != file.Name || !file.Matches(Draft)
        : ProfileName.Text.Trim() != Untitled || (_newProfile ? Draft.Count != 0 : Draft.Dirty);

    private void EndComparison()
    {
        _comparison = null;
        _comparisonPath = null;
        _showBreakdown = false;
        _comparisonFilter = WindowsProfileFilter.All;
        _comparisonOffset = 0;
        _listOffset = 0;
        PageScroll.ScrollToTop();
    }

    private void EditNewProfile(WindowsProfile? source)
    {
        EndComparison();
        if (source == null)
        {
            var next = new PreferenceDraft(Data);
            next.Catalog.UseReadingsFrom(Draft.Catalog);
            _draft = next;
        }
        else _comparison = source;
        _profilePath = null;
        _profile = null;
        _newProfile = true;
        Notice("");
        ProfileName.Text = source == null ? Untitled :
            source.Name.Length + 3 <= WindowsProfile.NameLimit ? source.Name + " 副本" : "方案副本";
        Render();
        ProfileName.Focus();
        ProfileName.SelectAll();
    }

    private void NewProfileClick(object sender, RoutedEventArgs args)
    {
        if (CanLeave(Window.GetWindow(this))) EditNewProfile(null);
    }

    private void CopyProfileClick(object sender, RoutedEventArgs args)
    {
        try { EditNewProfile(WindowsProfile.Capture(ProfileName.Text.Trim(), Draft)); }
        catch (InvalidDataException ex) { Notice(ex.Message, true); }
    }

    private async void SaveProfileClick(object sender, RoutedEventArgs args)
    {
        var owner = Window.GetWindow(this);
        string? path = _profilePath;
        string name = ProfileName.Text.Trim();
        try { WindowsProfile.ValidateName(name); }
        catch (InvalidDataException ex) { Notice(ex.Message, true); return; }
        if (path == null || sender == SaveProfileAs)
        {
            string suggestion = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var dialog = new SaveFileDialog
            {
                Title = "保存 Windows 目标方案", Filter = ProfileFilter, DefaultExt = ProfileExtension,
                FileName = suggestion + ProfileExtension, InitialDirectory = Path.GetDirectoryName(path) ?? "",
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(owner) != true) return;
            path = dialog.FileName;
            if (!path.EndsWith(ProfileExtension, StringComparison.OrdinalIgnoreCase)) path += ProfileExtension;
        }
        bool overwrite = File.Exists(path);
        if (overwrite && MessageBox.Show(owner, $"要覆盖已有的目标方案吗？\n{path}", "保存 Windows 目标方案",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await WriteProfileAsync(path, overwrite);
    }

    private Task WriteProfileAsync(string path, bool overwrite) => RunAsync("正在保存目标方案…", async token =>
    {
        if (_stale) throw new InvalidDataException("请先重新读取设置。");
        var file = WindowsProfile.Capture(ProfileName.Text.Trim(), Draft);
        await Task.Run(() => file.Write(path, overwrite, token), token);
        token.ThrowIfCancellationRequested();
        if (string.Equals(path, _comparisonPath, StringComparison.OrdinalIgnoreCase)) _comparisonPath = null;
        BindProfile(file, path);
        Notice("已保存目标方案，不含原值    " + Path.GetFileName(path));
        _profileNotice = true;
    }, save: true);

    private void BindProfile(WindowsProfile file, string path)
    {
        _profile = file;
        _profilePath = path;
        _newProfile = false;
        ProfileName.Text = file.Name;
    }

    private async void OpenProfileClick(object sender, RoutedEventArgs args)
    {
        bool compare = sender == CompareProfile;
        var dialog = new OpenFileDialog
        {
            Title = compare ? "选择方案 B" : "打开 Windows 目标方案", Filter = ProfileFilter
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await ReadProfileAsync(dialog.FileName, compare);
    }

    private Task ReadProfileAsync(string path, bool compare) => RunAsync("正在核对目标方案…", async token =>
    {
        var file = await Task.Run(() => WindowsProfile.Read(path, token), token);
        token.ThrowIfCancellationRequested();
        if (!compare && !_stale && Draft.Count == 0 && !ProfileModified && file.Compare(Draft).CanReplace)
            Adopt(file, path);
        else
        {
            EndComparison();
            _comparison = file;
            _comparisonPath = path;
            Notice(compare ? "" : "已保留方案 A。请核对差异后选用目标或替换整份方案。");
        }
    });

    private void Adopt(WindowsProfile file, string path)
    {
        _draft = file.Replace(Draft);
        BindProfile(file, path);
        EndComparison();
        Notice("已打开目标方案    " + Path.GetFileName(path));
        _profileNotice = true;
    }

    private void AdoptProfileClick(object sender, RoutedEventArgs args)
    {
        if (_comparison == null || _comparisonPath == null || _stale) return;
        if (MessageBox.Show(Window.GetWindow(this), "用方案 B 替换 A 的全部候选并打开编辑？A 未保存的修改将丢失。",
            "打开 Windows 目标方案", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { Adopt(_comparison, _comparisonPath); Render(); }
        catch (InvalidDataException ex) { Notice(ex.Message, true); }
    }

    private void MergeProfileClick(object sender, RoutedEventArgs args) => AddFromComparison(null);

    private void AddFromComparison(WindowsProfileRow? row)
    {
        if (_comparison == null || _stale || _showBreakdown) return;
        try
        {
            _comparison.Merge(Draft, row, _comparisonFilter);
            Notice("");
            Render();
        }
        catch (InvalidDataException ex) { Notice(ex.Message, true); }
    }
}
