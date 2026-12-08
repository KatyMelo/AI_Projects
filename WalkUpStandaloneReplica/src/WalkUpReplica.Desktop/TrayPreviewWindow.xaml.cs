using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class TrayPreviewWindow : Window
{
    private readonly IReadOnlyList<QueuedSample> _samples;

    public TrayPreviewWindow(IReadOnlyList<QueuedSample> samples)
    {
        InitializeComponent();
        _samples = samples;
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        TrayGrid.Children.Clear();
        TrayGrid.RowDefinitions.Clear();
        TrayGrid.ColumnDefinitions.Clear();
        UnmatchedList.ItemsSource = null;
        if (!int.TryParse(RowsInput.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var rows)
            || !int.TryParse(ColumnsInput.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var columns))
        {
            SummaryText.Text = "请输入整数行数（1–26）和列数（1–30）。";
            return;
        }
        try
        {
            var preview = TrayPreviewBuilder.Build(_samples, rows, columns);
            ShowPreview(preview);
        }
        catch (ArgumentOutOfRangeException)
        {
            SummaryText.Text = "行数须为 1–26，列数须为 1–30。";
        }
    }

    private void ShowPreview(TrayPreview preview)
    {
        TrayGrid.Children.Clear();
        TrayGrid.RowDefinitions.Clear();
        TrayGrid.ColumnDefinitions.Clear();
        for (var row = 0; row <= preview.Rows; row++) TrayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var col = 0; col <= preview.Columns; col++) TrayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var col = 1; col <= preview.Columns; col++) AddCell(new TextBlock { Text = col.ToString(CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Center }, 0, col);
        for (var row = 0; row < preview.Rows; row++)
        {
            AddCell(new TextBlock { Text = ((char)('A' + row)).ToString(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) }, row + 1, 0);
            for (var col = 1; col <= preview.Columns; col++)
            {
                preview.Records.TryGetValue(new TrayPosition(row, col), out var records);
                var count = records?.Count ?? 0;
                var label = $"{(char)('A' + row)}{col}";
                var cell = new Border
                {
                    Width = 60,
                    Height = 44,
                    Margin = new Thickness(2),
                    BorderBrush = Brushes.SlateGray,
                    BorderThickness = new Thickness(1),
                    Background = count > 1 ? Brushes.MistyRose : count == 1 ? Brushes.LightBlue : Brushes.White,
                    Child = new TextBlock
                    {
                        Text = count == 0 ? label : $"{label}\n{count} 条",
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                if (records is not null)
                    cell.ToolTip = string.Join(Environment.NewLine, records.Select(item => $"{item.Sample.Name} — {item.StatusLabel}"));
                AddCell(cell, row + 1, col);
            }
        }
        UnmatchedList.ItemsSource = preview.Unmatched;
        var duplicates = preview.Records.Count(entry => entry.Value.Count > 1);
        SummaryText.Text = $"本地记录位置重复：{duplicates} 处；未映射：{preview.Unmatched.Count} 条。白色不代表仪器空位。";
    }

    private void AddCell(UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        TrayGrid.Children.Add(element);
    }
}
