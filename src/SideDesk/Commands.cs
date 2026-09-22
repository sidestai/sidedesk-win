using System;
using System.Windows.Input;

namespace SideDesk
{
    public class ActivateCommand : ICommand
    {
        public void Execute(object? parameter)
        {
            var mainWindow = System.Windows.Application.Current.MainWindow;

            if (mainWindow == null)
            {
                return;
            }

            mainWindow.Activate();
        }

        public bool CanExecute(object? parameter)
        {
            return true;
        }

        /// <summary>ICommand 契约成员：本命令可执行性恒定（CanExecute 恒为 true），无需通知变更</summary>
#pragma warning disable CS0067 // 接口契约要求声明，但可执行性不变，永不触发
        public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067
    }
}
