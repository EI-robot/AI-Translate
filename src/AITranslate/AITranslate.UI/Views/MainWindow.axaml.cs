using AITranslate.UI.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AITranslate.UI.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnSourceInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        // Shift+Enter inserts a newline; Enter or Ctrl+Enter triggers translation.
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
        {
            return;
        }

        e.Handled = true;
        if (DataContext is MainWindowViewModel vm && vm.TranslateCommand.CanExecute(null))
        {
            vm.TranslateCommand.Execute(null);
        }
    }
}
