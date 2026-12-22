using System.Windows;
using System.Windows.Controls;
using Igloo.App.ViewModels;
namespace Igloo.App.Views;
public sealed partial class DataWizardPage : UserControl
{
    public DataWizardPage() => InitializeComponent();
    private void OnOpenHandoff(object sender, RoutedEventArgs e)
    {
        if (DataContext is DataWizardViewModel vm) vm.OpenHandoff();
    }
    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is DataWizardViewModel vm && Password is not null && Confirm is not null)
            vm.SetPasswords(Password.Password, Confirm.Password);
    }
}
