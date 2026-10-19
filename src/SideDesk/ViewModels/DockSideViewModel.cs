using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>一个侧栏子块（左侧或右侧）：宽度 + 浮动展开开关 + 浮动展开宽度</summary>
public sealed class DockSideViewModel : ViewModelBase
{
    private readonly MonitorCardViewModel _card;
    private readonly bool _isLeft;

    public DockSideViewModel(MonitorCardViewModel card, bool isLeft, string title)
    {
        _card = card;
        _isLeft = isLeft;
        Title = title;
        ApplyWidthCommand = new RelayCommand(ApplyWidth);
        ApplyHoverWidthCommand = new RelayCommand(ApplyHoverWidth);
    }

    /// <summary>子块标题（左侧栏 / 右侧栏）</summary>
    public string Title { get; }

    private string _widthText = "";
    /// <summary>侧栏宽度文本（失焦或回车提交）</summary>
    public string WidthText
    {
        get => _widthText;
        set => SetProperty(ref _widthText, value);
    }

    private bool _hoverOn;
    /// <summary>浮动展开开关（切换即写入设置并联动浮动宽度行显隐）</summary>
    public bool HoverOn
    {
        get => _hoverOn;
        set
        {
            if (!SetProperty(ref _hoverOn, value)) return;
            OnPropertyChanged(nameof(HoverWidthVisible));
            _card.Owner.OnHoverEnabled(_card, _isLeft, value);
        }
    }

    private string _hoverWidthText = "";
    /// <summary>浮动展开宽度文本（失焦或回车提交）</summary>
    public string HoverWidthText
    {
        get => _hoverWidthText;
        set => SetProperty(ref _hoverWidthText, value);
    }

    /// <summary>浮动宽度行可见（跟随开关）</summary>
    public bool HoverWidthVisible => HoverOn;

    public RelayCommand ApplyWidthCommand { get; }

    public RelayCommand ApplyHoverWidthCommand { get; }

    /// <summary>按状态填充（直接写字段加通知，避免加载期触发写入回调）</summary>
    public void Apply(Services.MonitorDockState state)
    {
        _widthText = (_isLeft ? state.LeftWidth : state.RightWidth).ToString();
        _hoverOn = _isLeft ? state.LeftHoverEnabled : state.RightHoverEnabled;
        _hoverWidthText = (_isLeft ? state.LeftHoverWidth : state.RightHoverWidth).ToString();
        OnPropertyChanged(nameof(WidthText));
        OnPropertyChanged(nameof(HoverOn));
        OnPropertyChanged(nameof(HoverWidthText));
        OnPropertyChanged(nameof(HoverWidthVisible));
    }

    /// <summary>提交宽度</summary>
    public void ApplyWidth() => _card.Owner.OnPanelWidth(_card, _isLeft, WidthText);

    /// <summary>提交浮动展开宽度</summary>
    public void ApplyHoverWidth() => _card.Owner.OnHoverWidth(_card, _isLeft, HoverWidthText);
}
