using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace HowToFishTrainer.App;
public partial class SaveBackupPanel : UserControl
{
    public SaveBackupPanel() => InitializeComponent();
    private void ChooseRoot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SaveBackupViewModel model) return;
        var dialog = new OpenFolderDialog { Title = "选择 How to Fish 的 Saves 目录" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) model.SaveRoot = dialog.FolderName;
    }
    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SaveBackupViewModel model) return;
        await model.RestoreSelectedAsync((entry, root) => MessageBox.Show(Window.GetWindow(this),
            $"恢复此备份？\n\n{entry.Display}\n\n目标：{root}\n\n同名存档将被覆盖，其余存档保留。恢复前会自动保存当前磁盘存档副本。请完全退出游戏。",
            "确认恢复存档", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK);
    }
}
