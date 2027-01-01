using System.IO;
using System.Windows;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private FieldSession _fields = new();
    private View _recoveryMode = View.Restore;

    private void RecoveryModeClick(object sender, RoutedEventArgs args)
    {
        var next = sender == FieldsTab ? View.Fields : View.Restore;
        if (next == _view) return;
        Notice("");
        SelectView(next);
    }

    private void UpdateRecoveryMode()
    {
        bool review = _view is View.Restore or View.Fields;
        if (review) _recoveryMode = _view;
        bool show = _view == View.Fields;
        DraftStatus.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        RecoveryModes.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        if (review)
        {
            SelectButton(BackupTab, !show);
            SelectButton(FieldsTab, show);
        }
        FieldFiles.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Open.Visibility = Save.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (!show) return;
        CompareFields.IsEnabled = _fields.Original != null;
        SaveFields.Visibility = _live ? Visibility.Visible : Visibility.Collapsed;
        SaveFields.IsEnabled = !_stale && _fields.Live != null;
        ExportFieldDiff.Visibility = _fields.Comparison != null ? Visibility.Visible : Visibility.Collapsed;
        ExportFieldDiff.IsEnabled = !_stale || _fields.Reference != null;
        CloseReference.Visibility = _fields.Reference != null ? Visibility.Visible : Visibility.Collapsed;
        CloseReference.Content = _live ? "改用本次" : "关闭对照";
    }

    private async void FieldOpenClick(object sender, RoutedEventArgs args)
    {
        bool second = sender == CompareFields;
        var dialog = new OpenFileDialog
        {
            Title = second ? "选择第二份字段记录" : "打开字段原值",
            Filter = "Windows 字段原值 (*.winfields.json)|*.winfields.json|JSON 文件 (*.json)|*.json"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await OpenFieldAsync(dialog.FileName, second);
    }

    private Task OpenFieldAsync(string path, bool second) => RunAsync("正在核对字段记录…", async token =>
    {
        var previous = _fields;
        var next = await Task.Run(() => previous.Open(path, second, token), token);
        token.ThrowIfCancellationRequested();
        _fields = next;
        ResetFieldView();
    });

    private async void FieldSaveClick(object sender, RoutedEventArgs args)
    {
        bool difference = sender == ExportFieldDiff;
        string extension = difference ? ".windiff.json" : ".winfields.json";
        var dialog = new SaveFileDialog
        {
            Title = difference ? "导出所有字段差异" : "保存当前读取的字段",
            Filter = $"Windows {(difference ? "字段差异" : "字段原值")} (*{extension})|*{extension}",
            DefaultExt = extension, OverwritePrompt = false,
            FileName = $"Windows-{DateTime.Now:yyyyMMdd-HHmmss}{extension}"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        string path = dialog.FileName;
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) path += extension;
        await SaveFieldAsync(path, difference);
    }

    private Task SaveFieldAsync(string path, bool difference) => RunAsync("正在保存字段文件…", async token =>
    {
        var source = _fields;
        bool stale = _stale;
        await Task.Run(async () =>
        {
            var bytes = source.Export(difference, stale);
            await FieldCommands.SaveNewAsync(path, bytes, token);
        }, token);
        token.ThrowIfCancellationRequested();
        Notice((difference ? "已导出全部字段差异    " : "已保存本次字段    ") + Path.GetFileName(path));
    }, save: true);

    private void ResetFieldView()
    {
        _fieldRule = null;
        _fieldFilter = FieldFilter.All;
        _listOffset = 0;
        Notice("");
        PageScroll.ScrollToTop();
    }

    private void CloseReferenceClick(object sender, RoutedEventArgs args)
    {
        _fields = _fields.CloseReference();
        ResetFieldView();
        Render();
    }

    private void ClearFields()
    {
        _fields = _fields.Clear();
        ResetFieldView();
        Render();
    }
}
