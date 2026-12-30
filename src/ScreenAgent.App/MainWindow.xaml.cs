using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenAgent.App.ViewModels;

namespace ScreenAgent.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
        e.Handled = true;
        var vm = Vm;
        if (vm is not null && vm.SendCommand.CanExecute(null)) vm.SendCommand.Execute(null);
    }

    private async void AddScheduled_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.AddScheduledAsync();
    }

    private void ProviderPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Vm?.ApplyProviderPreset();
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await vm.SaveSettingsAsync(ApiKeyBox.Password, clearApiKey: false);
        ApiKeyBox.Clear();
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await vm.SaveSettingsAsync(ApiKeyBox.Password, clearApiKey: false);
        ApiKeyBox.Clear();
        await vm.TestConnectionAsync();
    }

    private async void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var answer = MessageBox.Show(this,
            "Remove the saved API key? ScreenAgent will fall back to offline mode unless the Base URL points to a local model.",
            "Clear saved API key", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await vm.SaveSettingsAsync(newApiKey: null, clearApiKey: true);
        ApiKeyBox.Clear();
    }
}
