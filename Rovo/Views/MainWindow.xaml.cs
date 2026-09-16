using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Rovo.ViewModels;

namespace Rovo.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel;
    private readonly DispatcherTimer outputTimer;
    private bool waitingToClose;
    private bool choosingPath;
    private bool followOutput = true;
    private int outputFirstVisibleLine;
    private double outputHorizontalOffset;
    private int outputSelectionStart;
    private int outputSelectionLength;
    private int outputRevision;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        DataContext = viewModel;
        // Only the view owns dialogs, so a destructive move asks here before running.
        viewModel.ConfirmDestructiveAction = message =>
            MessageBox.Show(this, message, "确认移动", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                == MessageBoxResult.Yes;
        SourceInitialized += (_, _) => WindowBackdrop.Apply(this);
        viewModel.PropertyChanging += ViewModel_PropertyChanging;
        outputTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background,
            (_, _) => viewModel.DrainOutput(), Dispatcher);
        Closed += (_, _) =>
        {
            outputTimer.Stop();
            viewModel.PropertyChanging -= ViewModel_PropertyChanging;
        };
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs e) => await BrowseFolderAsync(isSource: true);

    private void SwapPaths_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.IsIdle) return;
        // Reading both before assigning makes this a swap rather than two overwrites.
        (viewModel.Source, viewModel.Destination) = (viewModel.Destination, viewModel.Source);
    }

    private async void BrowseDestination_Click(object sender, RoutedEventArgs e) => await BrowseFolderAsync(isSource: false);

    private async void BrowseSourceFile_Click(object sender, RoutedEventArgs e) => await BrowseFileAsync();

    private async Task BrowseFolderAsync(bool isSource)
    {
        if (choosingPath || !viewModel.IsIdle) return;
        choosingPath = true;
        try
        {
            var current = isSource ? viewModel.Source : viewModel.Destination;
            var exists = await Task.Run(() => System.IO.Directory.Exists(current));
            // The window may have closed or a copy started while a network path was checked.
            if (!IsLoaded || !viewModel.IsIdle) return;
            var dialog = new OpenFolderDialog
            {
                Title = isSource ? "选择源文件夹" : "选择目标文件夹",
                Multiselect = false
            };
            if (exists) dialog.InitialDirectory = current;
            if (dialog.ShowDialog(this) != true) return;
            if (isSource) viewModel.Source = dialog.FolderName;
            else viewModel.Destination = dialog.FolderName;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Win32Exception or ArgumentException)
        {
            if (IsLoaded)
                MessageBox.Show(this, $"无法打开文件夹选择器：{ex.Message}", "选择文件夹", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            choosingPath = false;
        }
    }

    // A single-file source is resolved into a folder plus a file filter when the
    // arguments are built; the destination stays a folder and the name is kept.
    private async Task BrowseFileAsync()
    {
        if (choosingPath || !viewModel.IsIdle) return;
        choosingPath = true;
        try
        {
            var current = viewModel.Source;
            var exists = await Task.Run(() => System.IO.File.Exists(current));
            if (!IsLoaded || !viewModel.IsIdle) return;
            var dialog = new OpenFileDialog
            {
                Title = "选择要复制的文件",
                Multiselect = false,
                CheckFileExists = true
            };
            if (exists)
            {
                var folder = System.IO.Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(folder)) dialog.InitialDirectory = folder;
            }
            if (dialog.ShowDialog(this) != true) return;
            viewModel.Source = dialog.FileName;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Win32Exception or ArgumentException)
        {
            if (IsLoaded)
                MessageBox.Show(this, $"无法打开文件选择器：{ex.Message}", "选择文件", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            choosingPath = false;
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!viewModel.IsRunning) return;
        e.Cancel = true;
        if (waitingToClose) return;

        var answer = MessageBox.Show(this,
            "当前操作尚未结束，是否取消并关闭 Rovo？\n\n已复制的文件会保留，中断的文件可能不完整。\n选择“否”可继续当前操作。",
            "正在复制", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        waitingToClose = true;
        viewModel.CancelCommand.Execute(null);
        if (viewModel.StartCommand.ExecutionTask is { } runningTask) await runningTask;
        waitingToClose = false;
        Close();
    }

    private void ViewModel_PropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Output)) return;
        // Read the old viewport before WPF replaces the bound text, not in TextChanged.
        followOutput = OutputBox.SelectionLength == 0 &&
            OutputBox.VerticalOffset >= OutputBox.ExtentHeight - OutputBox.ViewportHeight - 1;
        outputFirstVisibleLine = Math.Max(0, OutputBox.GetFirstVisibleLineIndex() - viewModel.OutputRemovedLines);
        outputHorizontalOffset = OutputBox.HorizontalOffset;
        var removed = viewModel.OutputRemovedCharacters;
        outputSelectionStart = Math.Max(0, OutputBox.SelectionStart - removed);
        var selectionEnd = Math.Max(0, OutputBox.SelectionStart + OutputBox.SelectionLength - removed);
        outputSelectionLength = selectionEnd - outputSelectionStart;
    }

    private void OutputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var revision = ++outputRevision;
        var follow = followOutput;
        var firstLine = outputFirstVisibleLine;
        var horizontal = outputHorizontalOffset;
        var start = outputSelectionStart;
        var length = outputSelectionLength;
        // Scroll after layout has updated the extent for the new text.
        Dispatcher.InvokeAsync(() =>
        {
            if (revision != outputRevision) return;
            if (follow)
                OutputBox.ScrollToEnd();
            else
            {
                start = Math.Min(start, OutputBox.Text.Length);
                OutputBox.Select(start, Math.Min(length, OutputBox.Text.Length - start));
                if (OutputBox.LineCount > 0)
                    OutputBox.ScrollToLine(Math.Min(firstLine, OutputBox.LineCount - 1));
            }
            OutputBox.ScrollToHorizontalOffset(horizontal);
        }, DispatcherPriority.Loaded);
    }
}
