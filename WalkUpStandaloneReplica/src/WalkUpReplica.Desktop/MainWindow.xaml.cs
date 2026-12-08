using System.Globalization;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class MainWindow : Window
{
    private readonly SampleQueue _queue;
    private readonly MethodTemplates _templates;
    private readonly ImportMaps _importMaps;
    private readonly InstrumentProfiles _instrumentProfiles;
    private readonly LocalWorkflows _workflows;
    private Guid? _editingId;
    private readonly List<(WorkflowColumn Column, ComboBox Input)> _additionalWorkflowInputs = [];

    public MainWindow() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WalkUpReplica"))
    {
    }

    internal MainWindow(string directory)
    {
        InitializeComponent();
        _queue = new SampleQueue(new QueueStore(Path.Combine(directory, "queue.json")));
        _templates = new MethodTemplates(Path.Combine(directory, "methods.json"));
        _importMaps = new ImportMaps(Path.Combine(directory, "import-maps.json"));
        _instrumentProfiles = new InstrumentProfiles(Path.Combine(directory, "instrument-profiles.json"));
        _workflows = new LocalWorkflows(Path.Combine(directory, "workflows.json"));
        RefreshQueue();
        RefreshTemplates();
        RefreshWorkflows();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var volume = ReadVolume();
            var sample = new SampleRequest(NameInput.Text.Trim(), OperatorInput.Text.Trim(),
                LocationInput.Text.Trim(), MethodInput.Text.Trim(), ResultInput.Text.Trim(),
                volume, DescriptionInput.Text.Trim(), ReadPriority(), ReadWorkflow(),
                InstrumentScope.Normalize(MethodInstrumentInput.Text), MethodWorkflowScope.Normalize(MethodWorkflowScopeInput.Text));
            if (_editingId is Guid id)
            {
                _queue.Update(id, sample);
            }
            else
            {
                _queue.Add(sample);
            }
            ResetEdit();
            NameInput.Clear();
            LocationInput.Clear();
            DescriptionInput.Clear();
            WorkflowValueInput.Text = "";
            foreach (var entry in _additionalWorkflowInputs) entry.Input.Text = "";
            RefreshQueue();
            StatusText.Text = "已保存到本地待处理列表；未连接 CDS 或提交样品。";
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"保存失败，本地列表未更改：{ex.Message}";
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private decimal? ReadVolume()
    {
        if (string.IsNullOrWhiteSpace(VolumeInput.Text))
        {
            return null;
        }
        if (!decimal.TryParse(VolumeInput.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.CurrentCulture, out var volume))
        {
            throw new ArgumentException("进样量不是有效数字。");
        }
        return volume;
    }

    private SamplePriority ReadPriority() => PriorityInput.SelectedIndex switch
    {
        0 => SamplePriority.High,
        1 => SamplePriority.Normal,
        2 => SamplePriority.Delayed,
        _ => throw new ArgumentException("请选择样品优先级。")
    };

    private void RapidSamples_Click(object sender, RoutedEventArgs e)
    {
        if (_editingId is not null)
        {
            StatusText.Text = "请先保存或取消当前样品修改。";
            return;
        }

        try
        {
            var common = new SampleRequest(NameInput.Text.Trim(), OperatorInput.Text.Trim(), "",
                MethodInput.Text.Trim(), ResultInput.Text.Trim(), ReadVolume(), DescriptionInput.Text.Trim(), ReadPriority(), ReadWorkflow(),
                InstrumentScope.Normalize(MethodInstrumentInput.Text), MethodWorkflowScope.Normalize(MethodWorkflowScopeInput.Text));
            var dialog = new RapidSamplesWindow(common) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Samples is null) return;
            _queue.AddRange(dialog.Samples);
            RefreshQueue();
            StatusText.Text = $"已加入 {dialog.Samples.Count} 个本地样品；尚未提交到 CDS。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText.Text = $"批量录入失败，本地列表未更改：{ex.Message}";
        }
    }

    private void AddTemplate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _templates.Add(new MethodTemplate(TemplateNameInput.Text.Trim(), MethodInput.Text.Trim(),
                ResultInput.Text.Trim(), ReadVolume(), WorkflowNames: MethodWorkflowScope.Normalize(MethodWorkflowScopeInput.Text),
                InstrumentIds: InstrumentScope.Normalize(MethodInstrumentInput.Text)));
            RefreshTemplates();
            StatusText.Text = "模板已保存到本机，尚未验证 CDS 方法。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText.Text = $"保存模板失败：{ex.Message}";
        }
    }

    private void ApplyTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (TemplatesCombo.SelectedItem is not MethodTemplate selected)
        {
            StatusText.Text = "请先选择方法模板。";
            return;
        }
        MethodInput.Text = selected.AcquisitionMethod;
        MethodInstrumentInput.Text = selected.InstrumentIds?.Replace("\n", Environment.NewLine) ?? "";
        MethodWorkflowScopeInput.Text = selected.WorkflowNames?.Replace("\n", Environment.NewLine) ?? "";
        ResultInput.Text = selected.ResultPath;
        VolumeInput.Text = selected.InjectionVolumeUl?.ToString(CultureInfo.CurrentCulture) ?? "";
        var estimate = selected.EstimatedRuntimeMinutes is decimal minutes
            ? $"预计运行时间 {minutes.ToString(CultureInfo.CurrentCulture)} 分钟（仅供参考）；"
            : "预计运行时间未知；";
        var priority = selected.MethodPriority is int value ? $"方法优先级 {value}（仅供参考）；" : "方法优先级未设置；";
        StatusText.Text = $"已填入模板；{estimate}{priority}尚未验证 CDS 方法或仪器限制。";
    }

    private void RemoveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (TemplatesCombo.SelectedItem is not MethodTemplate selected)
        {
            StatusText.Text = "请先选择方法模板。";
            return;
        }
        try
        {
            _templates.Remove(selected.Name);
            RefreshTemplates();
            StatusText.Text = "本地方法模板已删除，样品列表未改变。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"删除模板失败：{ex.Message}";
        }
    }

    private void RefreshTemplates()
    {
        var selectedName = (TemplatesCombo.SelectedItem as MethodTemplate)?.Name;
        var choices = _templates.AvailableForWorkflow((WorkflowInput.SelectedItem as LocalWorkflow)?.Name);
        TemplatesCombo.ItemsSource = choices;
        if (selectedName is not null)
            TemplatesCombo.SelectedItem = choices.FirstOrDefault(item =>
                string.Equals(item.Name, selectedName, StringComparison.OrdinalIgnoreCase));
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not QueuedSample selected)
        {
            StatusText.Text = "请先选择样品。";
            return;
        }

        if (selected.Status != DispatchStatus.Pending)
        {
            StatusText.Text = "只有本地待处理样品可以修改。";
            return;
        }
        _editingId = selected.Id;
        var sample = selected.Sample;
        NameInput.Text = sample.Name;
        OperatorInput.Text = sample.Operator;
        LocationInput.Text = sample.Location;
        PriorityInput.SelectedIndex = sample.Priority switch
        {
            SamplePriority.High => 0,
            SamplePriority.Normal => 1,
            SamplePriority.Delayed => 2,
            _ => throw new InvalidOperationException("未知的样品优先级。")
        };
        MethodInput.Text = sample.AcquisitionMethod;
        MethodInstrumentInput.Text = sample.MethodInstrumentIds?.Replace("\n", Environment.NewLine) ?? "";
        MethodWorkflowScopeInput.Text = sample.MethodWorkflowNames?.Replace("\n", Environment.NewLine) ?? "";
        ResultInput.Text = sample.ResultPath;
        VolumeInput.Text = sample.InjectionVolumeUl?.ToString(CultureInfo.CurrentCulture) ?? "";
        DescriptionInput.Text = sample.Description;
        RefreshWorkflows(sample.Workflow);
        WorkflowValueInput.Text = sample.Workflow?.Value ?? "";
        FormTitle.Text = "修改本地样品";
        SaveButton.Content = "保存修改";
        CancelEditButton.Visibility = Visibility.Visible;
        StatusText.Text = "正在修改本地样品；尚未提交到 CDS。";
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e)
    {
        ResetEdit();
        NameInput.Clear();
        LocationInput.Clear();
        DescriptionInput.Clear();
        RefreshWorkflows();
        StatusText.Text = "已取消修改。";
    }

    private void ResetEdit()
    {
        _editingId = null;
        FormTitle.Text = "新建样品";
        SaveButton.Content = "加入本地待处理列表";
        CancelEditButton.Visibility = Visibility.Collapsed;
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            using var stream = File.OpenRead(dialog.FileName);
            if (stream.Length > 10 * 1024 * 1024)
            {
                throw new InvalidDataException("CSV 文件不能超过 10 MB。");
            }
            var samples = SampleCsvImporter.Read(stream);
            _queue.AddRange(samples);
            RefreshQueue();
            StatusText.Text = $"已导入 {samples.Count} 个本地样品；尚未提交到 CDS。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText.Text = $"导入失败，本地列表未更改：{ex.Message}";
        }
    }

    private void MappedImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "CSV 文件 (*.csv)|*.csv|制表符文件 (*.tsv;*.txt)|*.tsv;*.txt|Excel 文件 (*.xls;*.xlsx)|*.xls;*.xlsx",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var delimiter = dialog.FilterIndex == 2 ? "\t" : ",";
        try
        {
            IReadOnlyList<string> headers;
            SampleExcelImporter? excel = null;
            if (dialog.FilterIndex == 3)
            {
                byte[] contents;
                using (var stream = File.OpenRead(dialog.FileName))
                {
                    if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException("导入文件不能超过 10 MB。");
                    contents = new byte[checked((int)stream.Length)];
                    stream.ReadExactly(contents);
                }
                IReadOnlyList<ExcelSheet> sheets;
                using (var snapshot = new MemoryStream(contents, writable: false))
                {
                    sheets = SampleExcelImporter.GetSheets(snapshot);
                }
                var sheet = sheets[0];
                if (sheets.Count > 1)
                {
                    var selection = new ExcelSheetWindow(sheets) { Owner = this };
                    if (selection.ShowDialog() != true || selection.SelectedSheet is null) return;
                    sheet = selection.SelectedSheet;
                }
                using var selectedSnapshot = new MemoryStream(contents, writable: false);
                excel = SampleExcelImporter.Open(selectedSnapshot, sheet.Index);
                headers = excel.Headers;
            }
            else
            {
                using var stream = File.OpenRead(dialog.FileName);
                if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException("导入文件不能超过 10 MB。");
                headers = SampleCsvImporter.ReadHeaders(stream, delimiter);
            }

            var mapping = new ImportMapWindow(headers, _importMaps, _workflows.Items) { Owner = this };
            if (mapping.ShowDialog() != true || mapping.Map is null) return;

            IReadOnlyList<SampleRequest> samples;
            if (excel is not null)
            {
                samples = excel.Read(mapping.Map, mapping.SelectedWorkflow);
            }
            else
            {
                using var stream = File.OpenRead(dialog.FileName);
                if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException("导入文件不能超过 10 MB。");
                samples = SampleCsvImporter.Read(stream, delimiter, mapping.Map, mapping.SelectedWorkflow);
            }
            var source = excel is null ? "" : $"来自工作表“{excel.SheetName}”。";
            var workflowNotice = mapping.SelectedWorkflow is null ? "不使用工作流。" :
                $"使用工作流“{mapping.SelectedWorkflow.Name}”；自定义列按同名表头逐行导入。";
            if (MessageBox.Show(this, $"{source}{workflowNotice}将 {samples.Count} 个样品加入本地列表？不会提交到 CDS。",
                    "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _queue.AddRange(samples);
            RefreshQueue();
            StatusText.Text = $"已导入 {samples.Count} 个本地样品；尚未提交到 CDS。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText.Text = $"导入失败，本地列表未更改：{ex.Message}";
        }
    }

    private void MoveSelected(int direction)
    {
        if (QueueGrid.SelectedItem is not QueuedSample selected)
        {
            StatusText.Text = "请先选择样品。";
            return;
        }

        try
        {
            _queue.Move(selected.Id, direction);
            RefreshQueue();
            QueueGrid.SelectedItem = _queue.Samples.Single(item => item.Id == selected.Id);
            StatusText.Text = "本地列表顺序已保存；不会影响 CDS 队列。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"移动失败：{ex.Message}";
        }
    }

    private void MoveToSectionTop_Click(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not QueuedSample selected)
        {
            StatusText.Text = "请先选择样品。";
            return;
        }
        try
        {
            _queue.MoveToSectionTop(selected.Id);
            RefreshQueue();
            QueueGrid.SelectedItem = _queue.Samples.Single(item => item.Id == selected.Id);
            StatusText.Text = "样品已移至本地优先级组首；不会影响 CDS 队列。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"移动失败：{ex.Message}";
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not QueuedSample selected)
        {
            StatusText.Text = "请先选择样品。";
            return;
        }

        try
        {
            _queue.Remove(selected.Id);
            if (_editingId == selected.Id)
            {
                ResetEdit();
            }
            RefreshQueue();
            StatusText.Text = "已从本地列表移除样品。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"移除失败：{ex.Message}";
        }
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not QueuedSample selected)
        {
            StatusText.Text = "请先选择样品。";
            return;
        }
        if (selected.Status is not (DispatchStatus.Dispatching or DispatchStatus.Unknown))
        {
            StatusText.Text = "只有提交结果未确认的样品可以记录人工核对。";
            return;
        }
        var dialog = new ReviewWindow(selected) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Outcome is null) return;
        try
        {
            _queue.RecordReview(selected.Id, dialog.Outcome.Value, dialog.Reviewer, dialog.Evidence);
            RefreshQueue();
            QueueGrid.SelectedItem = _queue.Samples.Single(item => item.Id == selected.Id);
            StatusText.Text = "已保存人工核对说明；未验证 CDS，也不会重新提交样品。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            StatusText.Text = $"保存人工核对失败：{ex.Message}";
        }
    }

    private void InspectCds_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 CDS 相关程序集（只读检查）",
            Filter = ".NET 程序集 (*.dll)|*.dll",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var report = CdsContractInspector.Inspect(dialog.FileNames);
            new CdsContractWindow(report) { Owner = this }.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or BadImageFormatException)
        {
            StatusText.Text = $"程序集检查失败：{ex.Message}";
        }
    }

    private void NativeCds_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueGrid.SelectedItem as QueuedSample;
        new CdsSessionWindow(_queue, selected, _instrumentProfiles.Items) { Owner = this }.ShowDialog();
        try
        {
            _queue.Refresh();
            RefreshQueue();
            StatusText.Text = "已刷新本地状态；运行 ID 不代表采集成功。结果未确认时必须在 CDS 核对，不能重试。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            StatusText.Text = $"无法刷新本地队列：{ex.Message}。请勿重试并核对 CDS。";
        }
    }

    private void TrayPreview_Click(object sender, RoutedEventArgs e)
    {
        new TrayPreviewWindow(_queue.Samples) { Owner = this }.ShowDialog();
    }

    private void Administration_Click(object sender, RoutedEventArgs e)
    {
        var workflow = ReadWorkflow();
        new AdministrationWindow(_instrumentProfiles, _templates, _importMaps, _workflows, _queue) { Owner = this }.ShowDialog();
        RefreshQueue();
        RefreshTemplates();
        RefreshWorkflows(workflow);
        WorkflowValueInput.Text = workflow?.Value ?? "";
    }

    private void RefreshQueue()
    {
        QueueGrid.ItemsSource = _queue.Samples;
    }

    private WorkflowValue? ReadWorkflow()
    {
        if (WorkflowInput.SelectedItem is not LocalWorkflow workflow) return null;
        return new WorkflowValue(workflow.Name, workflow.ColumnName, workflow.Required, WorkflowValueInput.Text,
            workflow.InstrumentId, workflow.AllowedValues, _additionalWorkflowInputs.Count == 0 ? null :
            _additionalWorkflowInputs.Select(entry => new WorkflowColumnValue(entry.Column.ColumnName,
                entry.Column.Required, entry.Input.Text, entry.Column.AllowedValues)).ToImmutableArray(),
            workflow.AdditionalInstrumentIds);
    }

    private void WorkflowInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _additionalWorkflowInputs.Clear();
        AdditionalWorkflowInputs.Children.Clear();
        if (WorkflowInput.SelectedItem is LocalWorkflow workflow)
        {
            WorkflowColumnLabel.Text = $"文本参数：{workflow.ColumnName}（{(workflow.Required ? "必填" : "可选")}）；" +
                $"仪器：{workflow.InstrumentId ?? "不限"}" +
                $"{(workflow.AdditionalInstrumentIds is null ? "" : "、" + workflow.AdditionalInstrumentIds.Replace("\n", "、"))}。需在 CDS 项目中存在。";
            WorkflowValueInput.IsEnabled = true;
            WorkflowValueInput.ItemsSource = workflow.AllowedValues?.Split('\n');
            if (workflow.AdditionalColumns is { } columns)
                foreach (var column in columns)
                {
                    AdditionalWorkflowInputs.Children.Add(new TextBlock
                    {
                        Text = $"文本参数：{column.ColumnName}（{(column.Required ? "必填" : "可选")}）",
                        Margin = new Thickness(0, 7, 0, 3), TextWrapping = TextWrapping.Wrap
                    });
                    var input = new ComboBox { IsEditable = true, Padding = new Thickness(6),
                        ItemsSource = column.AllowedValues?.Split('\n') };
                    AdditionalWorkflowInputs.Children.Add(input);
                    _additionalWorkflowInputs.Add((column, input));
                }
        }
        else
        {
            WorkflowColumnLabel.Text = "未选择工作流";
            WorkflowValueInput.IsEnabled = false;
            WorkflowValueInput.ItemsSource = null;
        }
        WorkflowValueInput.Text = "";
        if (_templates is not null) RefreshTemplates();
    }

    private void ClearWorkflow_Click(object sender, RoutedEventArgs e) => WorkflowInput.SelectedItem = null;

    private void RefreshWorkflows(WorkflowValue? snapshot = null)
    {
        var choices = _workflows.Items.ToList();
        LocalWorkflow? selected = null;
        if (snapshot is not null)
        {
            selected = new LocalWorkflow(snapshot.WorkflowName, snapshot.ColumnName, snapshot.Required, snapshot.InstrumentId,
                snapshot.AllowedValues, snapshot.AdditionalColumns?.Select(column =>
                    new WorkflowColumn(column.ColumnName, column.Required, column.AllowedValues)).ToImmutableArray(),
                snapshot.AdditionalInstrumentIds);
            if (!choices.Contains(selected)) choices.Insert(0, selected);
        }
        WorkflowInput.ItemsSource = choices;
        WorkflowInput.SelectedItem = selected;
        if (snapshot?.AdditionalColumns is { } values)
            for (var index = 0; index < values.Length; index++) _additionalWorkflowInputs[index].Input.Text = values[index].Value;
    }
}
