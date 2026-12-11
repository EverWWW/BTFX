using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using BTFX.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;

namespace BTFX.Views.Dialogs;

public partial class CameraDisplayParametersDialog : UserControl
{
    public CameraDisplayParametersDialog(ILocalizationService localization)
    {
        InitializeComponent();
        DataContext = new CameraDisplayParametersEditor(localization);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        DialogHost.Close("RootDialog");
    }
}

internal sealed class CameraDisplayParametersEditor : ObservableObject
{
    private readonly ILocalizationService _localization;
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, Common.Constants.CONFIG_DIRECTORY, "camera-display-parameters.json");
    private string? _saveError;

    public IReadOnlyList<CameraDisplayParameterRow> Parameters { get; }
    public RelayCommand SaveCommand { get; }
    public string? LoadWarning { get; }
    public string? SaveError
    {
        get => _saveError;
        private set => SetProperty(ref _saveError, value);
    }

    public CameraDisplayParametersEditor(ILocalizationService localization)
    {
        _localization = localization;
        Parameters =
        [
            new("Brightness", -15, 15, 1, 0, localization),
            new("Contrast", 0, 30, 1, 15, localization),
            new("Sharpness", 0, 127, 1, 64, localization),
            new("Gamma", 40, 500, 1, 100, localization),
            new("WhiteBalance", 1000, 10000, 50, 4500, localization),
            new("Saturation", 0, 60, 1, 30, localization),
            new("Focus", 0, 50, 1, 25, localization)
        ];
        if (!Load())
            LoadWarning = localization.GetString("CameraDisplayParameters.LoadWarning");

        SaveCommand = new RelayCommand(Save, () => Parameters.All(row => row.Error is null));
        foreach (var row in Parameters)
        {
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CameraDisplayParameterRow.Error))
                    SaveCommand.NotifyCanExecuteChanged();
            };
        }
    }

    private bool Load()
    {
        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_path));
            if (stored is null)
                return false;

            var valid = true;
            foreach (var row in Parameters)
            {
                if (stored.TryGetValue(row.Key, out var element)
                    && element.ValueKind == JsonValueKind.Number
                    && element.TryGetInt32(out var value)
                    && row.IsValid(value))
                {
                    row.SliderValue = value;
                }
                else
                {
                    valid = false;
                }
            }

            return valid;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private void Save()
    {
        var temporaryPath = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var values = Parameters.ToDictionary(row => row.Key, row => (int)row.SliderValue);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = _localization.GetString("CameraDisplayParameters.SaveError");
            return;
        }

        DialogHost.Close("RootDialog");
    }
}

internal sealed class CameraDisplayParameterRow(
    string key, int minimum, int maximum, int step, int initialValue, ILocalizationService localization) : ObservableObject
{
    private int _value = initialValue;
    private string _input = initialValue.ToString(CultureInfo.InvariantCulture);
    private string? _error;

    public string Key { get; } = key;
    public string Label { get; } = localization.GetString("CameraDisplayParameters." + key);
    public int Minimum { get; } = minimum;
    public int Maximum { get; } = maximum;
    public int Step { get; } = step;

    public bool IsValid(int value) => value >= Minimum && value <= Maximum && (value - Minimum) % Step == 0;

    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public string Input
    {
        get => _input;
        set
        {
            if (!SetProperty(ref _input, value))
                return;

            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                || parsed < Minimum || parsed > Maximum)
            {
                Error = localization.GetString("CameraDisplayParameters.InvalidValue", Minimum, Maximum);
                return;
            }

            if (!IsValid(parsed))
            {
                Error = localization.GetString("CameraDisplayParameters.InvalidStep", Step);
                return;
            }

            SetProperty(ref _value, parsed, nameof(SliderValue));
            Error = null;
        }
    }

    public double SliderValue
    {
        get => _value;
        set
        {
            var snapped = Minimum + (int)Math.Round((value - Minimum) / Step) * Step;
            snapped = Math.Clamp(snapped, Minimum, Maximum);
            SetProperty(ref _value, snapped);
            SetProperty(ref _input, snapped.ToString(CultureInfo.InvariantCulture), nameof(Input));
            Error = null;
        }
    }
}
