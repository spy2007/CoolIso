using CoolIso.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace CoolIso.App.Views;

public sealed partial class RunningView : UserControl
{
    public MainViewModel Vm { get; }

    public RunningView(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
    }

    private void OnCancel(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => Vm.Cancel();

    private void OnOpenOutput(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => Shell.OpenFolder(Vm.OutputDir);
}
