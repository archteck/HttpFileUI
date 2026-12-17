using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace HttpFileUI.Views;

/// <summary>Asks for the path or URL of an OpenAPI description. Returns it, or null when cancelled.</summary>
public partial class OpenApiDialog : Window
{
    private static readonly FilePickerFileType s_descriptions = new("OpenAPI descriptions") { Patterns = ["*.json", "*.yaml", "*.yml"] };

    public OpenApiDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
            }
        };
        Opened += (_, _) => SourceBox.Focus();
    }

    public static Task<string?> AskAsync(Window owner, string? initial)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new OpenApiDialog();
        dialog.SourceBox.Text = initial;
        return dialog.ShowDialog<string?>(owner);
    }

    private async void Browse_OnClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick an OpenAPI description",
            AllowMultiple = false,
            FileTypeFilter = [s_descriptions, FilePickerFileTypes.All],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            SourceBox.Text = path;
        }
    }

    private void Create_OnClick(object? sender, RoutedEventArgs e)
    {
        var source = SourceBox.Text?.Trim();
        if (!string.IsNullOrEmpty(source))
        {
            Close(source);
        }
    }

    private void Cancel_OnClick(object? sender, RoutedEventArgs e) => Close(null);
}
