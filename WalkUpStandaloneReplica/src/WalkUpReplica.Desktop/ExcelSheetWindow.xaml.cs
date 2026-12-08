using System.Windows;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class ExcelSheetWindow : Window
{
    public ExcelSheet? SelectedSheet { get; private set; }

    public ExcelSheetWindow(IReadOnlyList<ExcelSheet> sheets)
    {
        InitializeComponent();
        SheetsList.ItemsSource = sheets;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (SheetsList.SelectedItem is not ExcelSheet selected)
        {
            MessageBox.Show(this, "请选择一个工作表。", "选择工作表", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SelectedSheet = selected;
        DialogResult = true;
    }
}
