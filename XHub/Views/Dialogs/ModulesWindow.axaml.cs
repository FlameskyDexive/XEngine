using Avalonia.Controls;
using Avalonia.Interactivity;

namespace XHub.Views.Dialogs;

/// <summary>Manage-modules dialog (§3.4): toolchain status, license consent, diagnostics.</summary>
public partial class ModulesWindow : Window
{
    public ModulesWindow() => InitializeComponent();

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
