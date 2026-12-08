using System.Windows;
using System.Windows.Controls;
using System.IO;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class ImportMapWindow : Window
{
    public SampleColumnMap? Map { get; private set; }
    public LocalWorkflow? SelectedWorkflow { get; private set; }
    private readonly ImportMaps _maps;

    public ImportMapWindow(IReadOnlyList<string> headers, ImportMaps maps, IReadOnlyList<LocalWorkflow> workflows)
    {
        InitializeComponent();
        _maps = maps;
        WorkflowInput.ItemsSource = workflows;
        foreach (var (combo, name) in new (ComboBox, string)[]
        {
            (NameColumn, "Name"), (OperatorColumn, "Operator"), (LocationColumn, "Location"),
            (MethodColumn, "AcquisitionMethod"), (ResultColumn, "ResultPath"),
            (VolumeColumn, "InjectionVolumeUl"), (DescriptionColumn, "Description"), (PriorityColumn, "Priority")
        })
        {
            combo.ItemsSource = headers.Prepend("").ToArray();
            combo.SelectedItem = headers.Contains(name, StringComparer.Ordinal) ? name : "";
        }
        RefreshMaps();
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetMap(out var map)) return;
        Map = map;
        SelectedWorkflow = WorkflowInput.SelectedItem as LocalWorkflow;
        DialogResult = true;
    }

    private void ClearWorkflow_Click(object sender, RoutedEventArgs e) => WorkflowInput.SelectedItem = null;

    private bool TryGetMap(out SampleColumnMap? map)
    {
        map = null;
        var required = new[] { NameColumn, OperatorColumn, LocationColumn, MethodColumn, ResultColumn };
        if (required.Any(combo => combo.SelectedItem is not string value || string.IsNullOrEmpty(value)))
        {
            MessageBox.Show(this, "请映射全部必填字段。", "映射导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var choices = new[]
        {
            NameColumn.SelectedItem as string, OperatorColumn.SelectedItem as string, LocationColumn.SelectedItem as string,
            MethodColumn.SelectedItem as string, ResultColumn.SelectedItem as string,
            VolumeColumn.SelectedItem as string, DescriptionColumn.SelectedItem as string, PriorityColumn.SelectedItem as string
        };
        var selected = choices.Where(value => !string.IsNullOrEmpty(value)).ToArray();
        if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Length)
        {
            MessageBox.Show(this, "每个文件列只能映射一次。", "映射导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        map = new SampleColumnMap(choices[0]!, choices[1]!, choices[2]!, choices[3]!, choices[4]!, choices[5], choices[6], choices[7]);
        return true;
    }

    private void SaveMap_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetMap(out var map) || map is null) return;
        try
        {
            _maps.Add(new NamedImportMap(MapName.Text, map));
            RefreshMaps();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, "保存映射失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (SavedMaps.SelectedItem is not NamedImportMap selected)
        {
            MessageBox.Show(this, "请先选择映射。", "映射导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _maps.Remove(selected.Name);
            RefreshMaps();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "删除映射失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyMap_Click(object sender, RoutedEventArgs e)
    {
        if (SavedMaps.SelectedItem is not NamedImportMap selected)
        {
            MessageBox.Show(this, "请先选择映射。", "映射导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var columns = selected.Columns;
        var mappings = new (ComboBox Combo, string? Column)[]
        {
            (NameColumn, columns.Name), (OperatorColumn, columns.Operator), (LocationColumn, columns.Location),
            (MethodColumn, columns.AcquisitionMethod), (ResultColumn, columns.ResultPath),
            (VolumeColumn, columns.InjectionVolumeUl), (DescriptionColumn, columns.Description), (PriorityColumn, columns.Priority)
        };
        if (mappings.Any(item => !string.IsNullOrEmpty(item.Column) && !item.Combo.Items.Contains(item.Column)))
        {
            MessageBox.Show(this, "当前文件缺少此映射所需的列；原选择未更改。", "映射导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        foreach (var (combo, column) in mappings) combo.SelectedItem = column ?? "";
    }

    private void RefreshMaps() => SavedMaps.ItemsSource = _maps.Items;
}
