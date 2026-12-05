using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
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
    }

    private void FileItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DuplicateFileItemViewModel item })
        {
            _viewModel.InspectedFile = item;
        }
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
