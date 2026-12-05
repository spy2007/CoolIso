using CoolIso.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoolIso.App.Views;

public sealed partial class FailedView : UserControl
{
    public MainViewModel Vm { get; }

    public FailedView(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
    }

    private void OnRetry(object sender, RoutedEventArgs e) => Vm.ResetToIdle();

    private void OnOpenOutput(object sender, RoutedEventArgs e) => Shell.OpenFolder(Vm.OutputDir);
}
