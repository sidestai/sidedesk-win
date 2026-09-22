using System.Windows.Input;

namespace SideDesk.ViewModels;

/// <summary>
/// 轻量 <see cref="ICommand"/> 实现：把委托包装成命令供 XAML 绑定。
/// <see cref="CanExecuteChanged"/> 挂到 <see cref="CommandManager.RequerySuggested"/>，
/// 由 WPF 在用户交互后自动重估可用性，无需手动订阅。
/// </summary>
public class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    /// <summary>无参构造形态</summary>
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    /// <summary>带参构造形态（参数由 CommandParameter 传入）</summary>
    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <summary>未提供 canExecute 时恒为可用</summary>
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    /// <summary>
    /// 手动触发可用性重估。
    /// 仅用于 <see cref="CommandManager.RequerySuggested"/> 覆盖不到的场景
    /// （如后台线程改动了影响 CanExecute 的状态）。
    /// </summary>
    public void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();
}
