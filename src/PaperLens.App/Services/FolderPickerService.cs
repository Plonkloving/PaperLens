using Microsoft.Maui.Platform;
using PaperLens.Core.Services;
using Windows.Storage.Pickers;

namespace PaperLens.App.Services;

/// <summary>WinUI 原生文件夹选择器（通过窗口句柄初始化，供工作区切换选目录）。</summary>
public sealed class FolderPickerService
{
    private readonly FileLog _log;

    public FolderPickerService(FileLog log)
    {
        _log = log;
    }

    /// <summary>弹出系统文件夹选择框；用户取消或平台不可用时返回 null。</summary>
    public async Task<string?> PickFolderAsync(string? startPath = null, string? title = null)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            try
            {
                if (!string.IsNullOrWhiteSpace(title)) picker.CommitButtonText = title;
                picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Unspecified;
            }
            catch { /* 忽略可选项设置失败 */ }

            var mauiWindow = Application.Current?.Windows.FirstOrDefault();
            var platformView = mauiWindow?.Handler?.PlatformView;
            nint hwnd;
            if (platformView is Microsoft.UI.Xaml.Window win)
                hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
            else
                throw new InvalidOperationException("当前窗口尚未就绪，无法打开目录选择器。");

            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            _log.Warn("打开目录选择器失败：" + ex.Message);
            return null;
        }
    }
}
