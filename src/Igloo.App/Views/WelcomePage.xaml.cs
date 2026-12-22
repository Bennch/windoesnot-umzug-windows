using System.Windows;
using System.Windows.Controls;

namespace Igloo.App.Views;

public sealed partial class WelcomePage : UserControl
{
    private static bool _warningShown;

    public WelcomePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }
    // Once per process, not once per WelcomePage instance.
    private static bool TryClaimFirstShow()
    {
        if (_warningShown)
            return false;
        _warningShown = true;
        return true;
    }

    // The pre-release notice dialog was removed on purpose; the IN DEVELOPMENT badge stays until release.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = TryClaimFirstShow();
    }
}
