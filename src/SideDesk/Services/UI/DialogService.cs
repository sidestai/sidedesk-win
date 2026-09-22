using System.Windows;
using SideDesk.Framework;

namespace SideDesk.Services.UI;

/// <summary>
/// 对话框统一入口：集中解析 owner 窗口，收口散落的
/// <c>new XxxDialog { Owner = ... }.ShowDialog()</c> 与裸 <c>MessageBox.Show</c>。
/// <para>
/// 消息类方法委托给已有的 <see cref="ThemedMessageBox"/>（主题化消息框），
/// 不再重复实现渲染；窗口类方法负责 owner 解析与结果返回。
/// </para>
/// </summary>
public sealed class DialogService
{
    /// <summary>
    /// 解析当前应作为 owner 的窗口：优先活动窗口，回退主窗口。
    /// 对话框无 owner 时会失去模态性与居中基准，故统一在此兜底。
    /// </summary>
    public Window? ActiveOwner
    {
        get
        {
            var app = Application.Current;
            if (app is null) return null;
            foreach (Window w in app.Windows)
            {
                if (w.IsActive) return w;
            }
            return app.MainWindow;
        }
    }

    /// <summary>显示仅含"确定"的消息框</summary>
    public void ShowMessage(string message, string? title = null)
    {
        Run(() => ThemedMessageBox.Show(ActiveOwner, message, title));
    }

    /// <summary>显示"确定 / 取消"确认框，返回是否点击了"确定"</summary>
    public bool Confirm(string message, string? title = null)
    {
        var result = false;
        Run(() => result = ThemedMessageBox.Confirm(ActiveOwner, message, title));
        return result;
    }

    /// <summary>
    /// 以模态方式显示对话框，自动补 owner 与主题化。
    /// </summary>
    /// <returns>对话框的 <see cref="Window.DialogResult"/>；用户直接关窗时为 null</returns>
    public bool? ShowDialog(Window dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        dialog.Owner ??= ActiveOwner;
        if (!dialog.Owner!.IsVisible)
        {
            // owner 尚不可见时模态窗口会直接抛异常，退化为无 owner 显示
            dialog.Owner = null;
        }
        return dialog.ShowDialog();
    }

    /// <summary>
    /// 构造并模态显示对话框（默认构造），返回结果与实例——调用方常需要在关闭后读对话框属性
    /// （如 <c>AddShortcutDialog.BatchResults</c>），所以把实例一并交回。
    /// 集中构造也让「裸 new XxxDialog」从 UI 调用点消失（check-ui-decoupling 计数项）。
    /// </summary>
    public (bool? Result, T Dialog) ShowDialog<T>(Action<T>? configure = null) where T : Window, new()
    {
        var dialog = new T();
        configure?.Invoke(dialog);
        return (ShowDialog(dialog), dialog);
    }

    /// <summary>
    /// 统一的异常兜底：失败写日志并以消息框提示用户
    /// （约定「用户可见报错走 UI，日志是诊断面」）。
    /// </summary>
    /// <returns>执行成功返回 true</returns>
    public bool TryRun(Action action, string? errorTitle = null)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            RuntimeLog.Error("DialogService", $"操作失败: {ex}");
            ShowMessage(ex.Message, errorTitle);
            return false;
        }
    }

    /// <summary>把委托执行收拢到一处，便于后续统一加诊断/异常埋点</summary>
    private static void Run(Action action) => action();
}
