using System.Windows;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class RapidSamplesWindow : Window
{
    private readonly SampleRequest _common;
    public IReadOnlyList<SampleRequest>? Samples { get; private set; }

    public RapidSamplesWindow(SampleRequest common)
    {
        InitializeComponent();
        _common = common;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var lines = PositionsInput.Text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None).ToList();
            if (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            var samples = RapidSampleBuilder.Build(_common, lines);
            var preview = string.Join(Environment.NewLine, samples.Take(10).Select(sample => $"{sample.Name}  —  {sample.Location}"));
            if (samples.Count > 10) preview += $"{Environment.NewLine}……";
            if (_common.Workflow is not null)
                preview += $"{Environment.NewLine}全部样品使用自定义参数：" +
                    string.Join("；", _common.Workflow.Columns().Select(column => $"{column.ColumnName} = {column.Value}")) + "。";
            preview += $"{Environment.NewLine}方法的本地仪器 ID 范围：" +
                (_common.MethodInstrumentIds?.Replace("\n", "、") ?? "不限") + "。";
            preview += $"{Environment.NewLine}方法的本地工作流范围：" +
                (_common.MethodWorkflowNames?.Replace("\n", "、") ?? "不限") + "。";
            if (MessageBox.Show(this, $"共 {samples.Count} 个本地样品：{Environment.NewLine}{preview}{Environment.NewLine}加入本地列表？",
                    "确认批量录入", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            Samples = samples;
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "无法生成样品", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
