using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SideDesk.ViewModels;

/// <summary>
/// ViewModel 基类：提供 <see cref="INotifyPropertyChanged"/> 的最小实现。
/// 属性范式与 <c>Framework/AppSettings</c> 一致（私有字段 + setter 内通知），
/// 额外用 <see cref="CallerMemberNameAttribute"/> 免去手写属性名字符串。
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>触发属性变更通知；<paramref name="propertyName"/> 默认由编译器填入调用方属性名</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    /// <summary>
    /// 设置字段值，仅在值**实际变化**时触发通知。
    /// </summary>
    /// <returns>值发生变化返回 true；相同则返回 false 且不发通知（避免无效刷新）</returns>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
