using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DevToolsManager.App.ViewModels;

namespace DevToolsManager.App.Views;

public partial class ClassSetupView : UserControl
{
    private const long MaxConfigBytes = 256 * 1024;

    public ClassSetupView()
    {
        InitializeComponent();
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ClassSetupViewModel vm || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open setup block",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Setup block") { Patterns = ["*.txt", "*.conf", "*.cfg", "*.dtm"] },
                    FilePickerFileTypes.All,
                ],
            });
            if (files.Count == 0)
            {
                return;
            }

            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > MaxConfigBytes)
            {
                vm.ErrorMessage = "That file is too large to be a setup block.";
                return;
            }

            using var reader = new StreamReader(stream);
            vm.ConfigText = await reader.ReadToEndAsync();
            vm.ErrorMessage = "";
        }
        catch (Exception ex)
        {
            vm.ErrorMessage = $"Could not open the file: {ex.Message}";
        }
    }
}
