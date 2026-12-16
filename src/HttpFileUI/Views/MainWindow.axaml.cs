using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HttpFileUI.ViewModels;

namespace HttpFileUI.Views;

public partial class MainWindow : Window
{
    private static readonly FilePickerFileType s_httpFiles = new("HTTP request files") { Patterns = ["*.http", "*.rest"] };
    private bool _initialized;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        Editor.NewLine = "\n";
        // The editor takes Enter for itself: catch the send shortcuts before it does.
        Editor.AddHandler(KeyDownEvent, Editor_OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty && ViewModel is { } vm)
            {
                vm.SetCaretLine(LineOf(Editor.Text, Editor.CaretIndex));
            }
        };
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_initialized || ViewModel is not { } vm)
        {
            return;
        }

        _initialized = true;
        vm.Ask = (title, message, buttons) => ChoiceDialog.AskAsync(this, title, message, buttons, defaultIndex: 0, accentIndex: 0);
        vm.PickNewFilePath = PickNewFilePathAsync;
        await vm.InitializeAsync();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (_closeConfirmed || ViewModel is not { IsDirty: true } vm)
        {
            return;
        }

        e.Cancel = true;
        if (await vm.ConfirmLeaveAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    internal static int LineOf(string? text, int index)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var line = 0;
        var end = Math.Min(index, text.Length);
        for (var i = 0; i < end; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static int IndexOfLine(string? text, int line)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var index = 0;
        for (var current = 0; current < line; current++)
        {
            var next = text.IndexOf('\n', index);
            if (next < 0)
            {
                return text.Length;
            }

            index = next + 1;
        }

        return index;
    }

    private void Request_OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: RequestItemViewModel item })
        {
            var start = IndexOfLine(Editor.Text, item.Block.RequestLine);
            Editor.Focus();
            Editor.SelectionStart = Editor.SelectionEnd = start;
            Editor.CaretIndex = start;
        }
    }

    private void Editor_OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var send = (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) || e.Key == Key.F5;
        if (send)
        {
            e.Handled = true;
            vm.SetCaretLine(LineOf(Editor.Text, Editor.CaretIndex));
            if (vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
            }
        }
        else if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            vm.SaveCommand.Execute(null);
        }
    }

    private void Request_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is { } vm && vm.SendCommand.CanExecute(null))
        {
            vm.SendCommand.Execute(null);
        }
    }

    private async Task<string?> PickNewFilePathAsync()
    {
        var options = new FilePickerSaveOptions
        {
            Title = "New .http file",
            SuggestedFileName = "requests.http",
            DefaultExtension = "http",
            FileTypeChoices = [s_httpFiles],
        };
        if (ViewModel?.RootFolder is { } root && Directory.Exists(root))
        {
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(root);
        }

        var file = await StorageProvider.SaveFilePickerAsync(options);
        return file?.TryGetLocalPath();
    }

    private async void BrowseRoot_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var options = new FolderPickerOpenOptions { Title = "Pick the folder with your .http files", AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(vm.RootFolder) && Directory.Exists(vm.RootFolder))
        {
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(vm.RootFolder);
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            vm.RootFolder = path;
            vm.ScanCommand.Execute(null);
        }
    }

    private async void OpenFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a .http file",
            AllowMultiple = false,
            FileTypeFilter = [s_httpFiles, FilePickerFileTypes.All],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await vm.OpenPathAsync(path);
        }
    }

    private async void OpenFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { FilePath: { } path } vm && Path.GetDirectoryName(path) is { } dir
                                                  && !await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(dir)))
        {
            vm.StatusMessage = $"Couldn't open {dir}.";
        }
    }

    private async void CopyCurl_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && vm.BuildCurl() is { } command)
        {
            await CopyAsync(command);
            vm.StatusMessage = "Copied the curl command (it has every value filled in, secrets too).";
        }
    }

    private async void CopyBody_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasResponse: true } vm)
        {
            await CopyAsync(vm.ResponseBody);
            vm.StatusMessage = "Copied the response body.";
        }
    }

    private async void SaveBody_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { LastResponseBody: { } body } vm)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the response body",
            SuggestedFileName = "response",
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, body);
            vm.StatusMessage = $"Saved the body to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.StatusMessage = $"Couldn't save: {ex.Message}";
        }
    }

    private async Task CopyAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private void Exit_OnClick(object? sender, RoutedEventArgs e) => Close();
}
