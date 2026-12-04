using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MFAAvalonia.Extensions;
using SukiUI.Dialogs;
using System;

namespace MFAAvalonia.ViewModels.Other;

/// <summary>
/// 「新建分组 / 重命名分组」的小对话框：输入一个分组名，确定时交给 <see cref="_onConfirm"/>；
/// 它返回 false（比如已经有同名的分组）时就留在对话框里显示原因。
/// </summary>
public partial class TabGroupNameDialogViewModel : ViewModelBase
{
    private readonly ISukiDialog _dialog;
    private readonly Func<string, bool> _onConfirm;

    public TabGroupNameDialogViewModel(ISukiDialog dialog, string title, string initialName, Func<string, bool> onConfirm)
    {
        _dialog = dialog;
        _onConfirm = onConfirm;
        _title = title;
        _name = initialName ?? string.Empty;
    }

    public string PlaceholderText => "TabGroupNameRequired".ToLocalization();

    public string CancelText => "ButtonCancel".ToLocalization();

    public string ConfirmText => "Confirm".ToLocalization();

    [ObservableProperty] private string _title;

    [ObservableProperty] private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    [RelayCommand]
    private void Confirm()
    {
        Error = null;
        var name = Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            Error = "TabGroupNameRequired".ToLocalization();
            return;
        }

        if (!_onConfirm(name))
        {
            Error = "TabGroupNameExists".ToLocalization();
        }
        else
        {
            _dialog.Dismiss();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _dialog.Dismiss();
    }
}
