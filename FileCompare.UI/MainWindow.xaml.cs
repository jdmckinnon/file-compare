using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FileCompare.UI.ViewModels;
using Wpf.Ui.Controls;

namespace FileCompare.UI;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        Resources.Add("InvertBoolConverter", new InvertBoolConverter());
        Resources.Add("InvertBoolToVisConverter", new InvertBoolToVisConverter());
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.ScrollToGroupRequested += group =>
        {
            GroupsListBox.UpdateLayout();
            GroupsListBox.ScrollIntoView(group);
        };
    }

    private void FileItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindAncestor<CheckBox>(dep) is not null)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: DuplicateFileItemViewModel item })
        {
            _viewModel.ToggleInspectFile(item);
        }
    }

    private void InspectedImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: InspectedItemViewModel slot })
        {
            _viewModel.OpenLightboxCommand.Execute(slot);
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsLightboxOpen)
            {
                _viewModel.CloseLightboxCommand.Execute(null);
            }
            else if (_viewModel.IsAttributesOpen)
            {
                _viewModel.CloseAttributesCommand.Execute(null);
            }
            else if (_viewModel.IsHelpOpen)
            {
                _viewModel.CloseHelpCommand.Execute(null);
            }
        }
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}

internal sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : value;
}

internal sealed class InvertBoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
