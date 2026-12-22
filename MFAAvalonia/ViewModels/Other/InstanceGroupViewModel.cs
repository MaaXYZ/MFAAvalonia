using CommunityToolkit.Mvvm.ComponentModel;
using MFAAvalonia.ViewModels;

namespace MFAAvalonia.ViewModels.Other;

/// <summary>
/// 标签栏上方分组条里的一项：「全部」，或者按实例名前缀（第一个 '-' 之前）分出来的一组。
/// </summary>
public partial class InstanceGroupViewModel : ViewModelBase
{
    public InstanceGroupViewModel(string key)
    {
        Key = key;
    }

    /// <summary>分组的标识：<see cref="InstanceTabGrouping.AllKey"/>、实例名前缀，或 <see cref="InstanceTabGrouping.UngroupedKey"/>。</summary>
    public string Key { get; }

    [ObservableProperty] private string _displayName = string.Empty;

    [ObservableProperty] private int _count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private int _runningCount;

    /// <summary>组里有实例正在跑任务（分组名后面显示绿色小圆点）。</summary>
    public bool IsRunning => RunningCount > 0;

    [ObservableProperty] private bool _isActive;
}
