using System.Windows.Input;
using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>
/// 异步 <see cref="ICommand"/> 实现：包装 <see cref="Task"/> 型委托，
/// 执行期间自动禁用自身（防重入双击），并可挂 <see cref="OnError"/> 兜底异常。
/// </summary>
/// <remarks>
/// <see cref="ICommand.Execute"/> 是同步签名，此处按 async void 语义发起后不等待，
/// 因此**异常必须被捕获**——否则会逃逸到 UI 线程导致进程崩溃。
/// </remarks>
public class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private bool _isRunning;

    /// <summary>无参构造形态</summary>
    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    /// <summary>带参构造形态（参数由 CommandParameter 传入）</summary>
    public AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <summary>执行中标志；可用于绑定"加载中"态</summary>
    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>异常兜底回调（默认写 RuntimeLog）；参数为捕获到的异常</summary>
    public Action<Exception>? OnError { get; set; }

    /// <summary>执行中返回 false，防止重入</summary>
    public bool CanExecute(object? parameter) => !_isRunning && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        IsRunning = true;
        try
        {
            await _execute(parameter);
        }
        catch (Exception ex)
        {
            // async void 中异常不捕获会直接崩进程，必须兜住
            if (OnError is not null) OnError(ex);
            else RuntimeLog.Error("ViewModel", $"异步命令执行失败: {ex}");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
