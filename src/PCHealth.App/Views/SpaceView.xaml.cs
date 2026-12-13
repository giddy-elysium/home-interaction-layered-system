using System.Windows.Controls;
using System.Windows.Input;
using PCHealth.App.ViewModels;

namespace PCHealth.App.Views;

public partial class SpaceView : UserControl
{
    public SpaceView() => InitializeComponent();

    private SpaceScanViewModel? Scan => (DataContext as SpaceViewModel)?.Scan;

    private void FolderList_MouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        Scan?.OpenCommand.Execute(FolderList.SelectedItem as FolderRow);

    /// <summary>Enter opens the selected folder; Backspace goes up, like File Explorer.</summary>
    private void FolderList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Scan?.OpenCommand.Execute(FolderList.SelectedItem as FolderRow); e.Handled = true; }
        else if (e.Key == Key.Back) { Scan?.UpCommand.Execute(null); e.Handled = true; }
    }
}
