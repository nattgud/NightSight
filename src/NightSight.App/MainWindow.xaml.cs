using System.Windows;
using System.Windows.Controls;
using NightSight.App.ViewModels;
using Wpf.Ui.Controls;

namespace NightSight.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow() => InitializeComponent();

    /// <summary>Byter sida när ett menyval markeras – med mus, tangentbord eller skärmläsare.</summary>
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string key } && DataContext is MainViewModel vm && vm.CurrentKey != key)
        {
            vm.Navigate(key);
        }
    }
}
