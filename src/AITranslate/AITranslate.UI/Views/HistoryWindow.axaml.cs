using AITranslate.UI.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AITranslate.UI.Views;

public partial class HistoryWindow : Window
{
    public HistoryWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is HistoryViewModel viewModel)
        {
            await viewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is HistoryViewModel viewModel)
        {
            e.Handled = true;
            await viewModel.SearchCommand.ExecuteAsync(null);
        }
    }
}
