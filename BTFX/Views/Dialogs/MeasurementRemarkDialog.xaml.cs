using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;

namespace BTFX.Views.Dialogs;

public partial class MeasurementRemarkDialog : UserControl
{
    private readonly Func<string, Task<bool>> _save;

    public MeasurementRemarkDialog(string? remark, Func<string, Task<bool>> save)
    {
        InitializeComponent();
        _save = save;
        RemarkInput.Text = remark ?? string.Empty;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RemarkInput.Focus();
        RemarkInput.CaretIndex = RemarkInput.Text.Length;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogHost.Close("RootDialog");

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        if (Form.IsEnabled)
            DialogHost.Close("RootDialog");
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        SaveError.Visibility = Visibility.Collapsed;
        Form.IsEnabled = false;
        try
        {
            if (await _save(RemarkInput.Text.Trim()))
                DialogHost.Close("RootDialog");
            else
                SaveError.Visibility = Visibility.Visible;
        }
        finally
        {
            Form.IsEnabled = true;
        }
    }
}
