using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class AdministrationWindow : Window
{
    private readonly InstrumentProfiles _profiles;
    private readonly MethodTemplates _templates;
    private readonly ImportMaps _maps;
    private readonly LocalWorkflows _workflows;
    private readonly SampleQueue _queue;
    private string? _originalName;
    private string? _originalTemplateName;
    private string? _originalMapName;
    private string? _originalWorkflowName;
    private readonly ObservableCollection<WorkflowColumnEdit> _additionalColumns = [];

    public AdministrationWindow(InstrumentProfiles profiles, MethodTemplates templates, ImportMaps maps, LocalWorkflows workflows, SampleQueue queue)
    {
        InitializeComponent();
        _profiles = profiles;
        _templates = templates;
        _maps = maps;
        _workflows = workflows;
        _queue = queue;
        AdditionalColumnsGrid.ItemsSource = _additionalColumns;
        RefreshProfiles();
        RefreshTemplates();
        RefreshMaps();
        RefreshWorkflows();
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not InstrumentProfile profile) return;
        _originalName = profile.Name;
        NameInput.Text = profile.Name;
        InstrumentInput.Text = profile.InstrumentId;
        ProjectInput.Text = profile.ProjectId;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        ProfilesList.SelectedItem = null;
        _originalName = null;
        NameInput.Clear();
        InstrumentInput.Clear();
        ProjectInput.Clear();
        StatusText.Text = "正在新建本地仪器配置。";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = new InstrumentProfile(NameInput.Text, InstrumentInput.Text, ProjectInput.Text);
            _profiles.Save(profile, _originalName);
            RefreshProfiles();
            ProfilesList.SelectedItem = _profiles.Items.Single(item => string.Equals(item.Name, profile.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            StatusText.Text = "已保存本地配置；未验证 CDS 仪器或项目。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"保存配置失败：{ex.Message}";
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not InstrumentProfile profile)
        {
            StatusText.Text = "请先选择要删除的配置。";
            return;
        }
        if (MessageBox.Show(this, $"删除本地配置“{profile.Name}”？不会修改 CDS。", "确认删除",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _profiles.Remove(profile.Name);
            RefreshProfiles();
            New_Click(sender, e);
            StatusText.Text = "已删除本地配置；未修改 CDS。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"删除配置失败：{ex.Message}";
        }
    }

    private void Limits_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new LocalLimitsWindow(_queue.GetLimits()) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Limits is null) return;
            _queue.SetLimits(dialog.Limits);
            StatusText.Text = "已保存本地录入限制；不是仪器安全联锁。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
        {
            StatusText.Text = $"本地限制保存失败：{ex.Message}";
        }
    }

    private void CheckConfiguration_Click(object sender, RoutedEventArgs e)
    {
        var warnings = LocalConfigurationChecks.FindWarnings(_templates.Items, _workflows.Items, _profiles.Items);
        ConfigurationWarnings.ItemsSource = warnings;
        ConfigurationCheckSummary.Text = $"已检查；{warnings.Count} 条警告。配置变化后须重新检查。";
        StatusText.Text = "仅检查本窗口载入或保存的本地引用；没有验证 CDS 或未保存的编辑。";
    }

    private void TemplatesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TemplatesList.SelectedItem is not MethodTemplate template) return;
        _originalTemplateName = template.Name;
        TemplateNameInput.Text = template.Name;
        TemplateDescriptionInput.Text = template.Description ?? "";
        TemplatePriorityInput.Text = template.MethodPriority?.ToString(CultureInfo.CurrentCulture) ?? "";
        MethodInput.Text = template.AcquisitionMethod;
        ResultInput.Text = template.ResultPath;
        VolumeInput.Text = template.InjectionVolumeUl?.ToString(CultureInfo.CurrentCulture) ?? "";
        EstimatedRuntimeInput.Text = template.EstimatedRuntimeMinutes?.ToString(CultureInfo.CurrentCulture) ?? "";
        TemplateWorkflowInput.Text = template.WorkflowNames?.Replace("\n", Environment.NewLine) ?? "";
        TemplateInstrumentInput.Text = template.InstrumentIds?.Replace("\n", Environment.NewLine) ?? "";
        TemplateAvailableInput.IsChecked = template.AvailableForSubmission;
    }

    private void NewTemplate_Click(object sender, RoutedEventArgs e)
    {
        TemplatesList.SelectedItem = null;
        _originalTemplateName = null;
        TemplateNameInput.Clear();
        TemplateDescriptionInput.Clear();
        TemplatePriorityInput.Clear();
        MethodInput.Clear();
        ResultInput.Clear();
        VolumeInput.Clear();
        EstimatedRuntimeInput.Clear();
        TemplateWorkflowInput.Clear();
        TemplateInstrumentInput.Clear();
        TemplateAvailableInput.IsChecked = true;
        StatusText.Text = "正在新建本地方法模板。";
    }

    private void SaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            decimal? volume = null;
            if (!string.IsNullOrWhiteSpace(VolumeInput.Text))
            {
                if (!decimal.TryParse(VolumeInput.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                        CultureInfo.CurrentCulture, out var value))
                    throw new ArgumentException("进样量不是有效数字。");
                volume = value;
            }
            decimal? estimatedRuntime = null;
            if (!string.IsNullOrWhiteSpace(EstimatedRuntimeInput.Text))
            {
                if (!decimal.TryParse(EstimatedRuntimeInput.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                        CultureInfo.CurrentCulture, out var value))
                    throw new ArgumentException("预计运行时间不是有效数字。");
                estimatedRuntime = value;
            }
            int? methodPriority = null;
            if (!string.IsNullOrWhiteSpace(TemplatePriorityInput.Text))
            {
                if (!int.TryParse(TemplatePriorityInput.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value))
                    throw new ArgumentException("方法优先级必须为 1 到 9 的整数。");
                methodPriority = value;
            }
            var description = string.IsNullOrWhiteSpace(TemplateDescriptionInput.Text) ? null : TemplateDescriptionInput.Text;
            var template = new MethodTemplate(TemplateNameInput.Text, MethodInput.Text.Trim(), ResultInput.Text.Trim(),
                volume, TemplateAvailableInput.IsChecked == true, estimatedRuntime, TemplateWorkflowInput.Text,
                methodPriority, description, TemplateInstrumentInput.Text);
            if (_originalTemplateName is null) _templates.Add(template);
            else _templates.Update(_originalTemplateName, template);
            RefreshTemplates();
            TemplatesList.SelectedItem = _templates.Items.Single(item => string.Equals(item.Name, template.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            StatusText.Text = "已保存本地模板；尚未验证 CDS 方法。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"保存模板失败：{ex.Message}";
        }
    }

    private void DeleteTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (TemplatesList.SelectedItem is not MethodTemplate template)
        {
            StatusText.Text = "请先选择要删除的模板。";
            return;
        }
        if (MessageBox.Show(this, $"删除本地模板“{template.Name}”？不会修改已有样品或 CDS 方法。",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _templates.Remove(template.Name);
            RefreshTemplates();
            NewTemplate_Click(sender, e);
            StatusText.Text = "已删除本地模板；未修改 CDS。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"删除模板失败：{ex.Message}";
        }
    }

    private void MapsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MapsList.SelectedItem is not NamedImportMap map) return;
        _originalMapName = map.Name;
        MapNameInput.Text = map.Name;
        MapSampleInput.Text = map.Columns.Name;
        MapOperatorInput.Text = map.Columns.Operator;
        MapLocationInput.Text = map.Columns.Location;
        MapMethodInput.Text = map.Columns.AcquisitionMethod;
        MapResultInput.Text = map.Columns.ResultPath;
        MapVolumeInput.Text = map.Columns.InjectionVolumeUl ?? "";
        MapDescriptionInput.Text = map.Columns.Description ?? "";
        MapPriorityInput.Text = map.Columns.Priority ?? "";
    }

    private void NewMap_Click(object sender, RoutedEventArgs e)
    {
        MapsList.SelectedItem = null;
        _originalMapName = null;
        foreach (var input in new[] { MapNameInput, MapSampleInput, MapOperatorInput, MapLocationInput,
                     MapMethodInput, MapResultInput, MapVolumeInput, MapDescriptionInput, MapPriorityInput })
            input.Clear();
        StatusText.Text = "正在新建本地导入映射。";
    }

    private void SaveMap_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var columns = new SampleColumnMap(MapSampleInput.Text, MapOperatorInput.Text, MapLocationInput.Text,
                MapMethodInput.Text, MapResultInput.Text, Optional(MapVolumeInput.Text),
                Optional(MapDescriptionInput.Text), Optional(MapPriorityInput.Text));
            var map = new NamedImportMap(MapNameInput.Text, columns);
            if (_originalMapName is null) _maps.Add(map);
            else _maps.Update(_originalMapName, map);
            RefreshMaps();
            MapsList.SelectedItem = _maps.Items.Single(item => string.Equals(item.Name, map.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            StatusText.Text = "已保存本地映射；导入时会检查文件表头。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"保存映射失败：{ex.Message}";
        }
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (MapsList.SelectedItem is not NamedImportMap map)
        {
            StatusText.Text = "请先选择要删除的映射。";
            return;
        }
        if (MessageBox.Show(this, $"删除本地映射“{map.Name}”？不会修改已有样品。",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _maps.Remove(map.Name);
            RefreshMaps();
            NewMap_Click(sender, e);
            StatusText.Text = "已删除本地映射。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"删除映射失败：{ex.Message}";
        }
    }

    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private void WorkflowsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WorkflowsList.SelectedItem is not LocalWorkflow workflow) return;
        _originalWorkflowName = workflow.Name;
        WorkflowNameInput.Text = workflow.Name;
        WorkflowColumnInput.Text = workflow.ColumnName;
        WorkflowInstrumentInput.Text = string.Join(Environment.NewLine,
            new[] { workflow.InstrumentId, workflow.AdditionalInstrumentIds?.Replace("\n", Environment.NewLine) }
                .Where(value => value is not null));
        WorkflowRequiredInput.IsChecked = workflow.Required;
        WorkflowAllowedValuesInput.Text = workflow.AllowedValues?.Replace("\n", Environment.NewLine) ?? "";
        _additionalColumns.Clear();
        if (workflow.AdditionalColumns is { } columns)
            foreach (var column in columns)
                _additionalColumns.Add(new WorkflowColumnEdit
                {
                    ColumnName = column.ColumnName, Required = column.Required,
                    AllowedValues = column.AllowedValues?.Replace("\n", Environment.NewLine) ?? ""
                });
    }

    private void NewWorkflow_Click(object sender, RoutedEventArgs e)
    {
        WorkflowsList.SelectedItem = null;
        _originalWorkflowName = null;
        WorkflowNameInput.Clear();
        WorkflowColumnInput.Clear();
        WorkflowInstrumentInput.Clear();
        WorkflowAllowedValuesInput.Clear();
        WorkflowRequiredInput.IsChecked = false;
        _additionalColumns.Clear();
        StatusText.Text = "正在新建本地工作流。";
    }

    private void SaveWorkflow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!AdditionalColumnsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
                !AdditionalColumnsGrid.CommitEdit(DataGridEditingUnit.Row, true))
                throw new ArgumentException("请完成附加列编辑。");
            var columns = _additionalColumns.Select(column => new WorkflowColumn(column.ColumnName.Trim(),
                column.Required, column.AllowedValues)).ToImmutableArray();
            var scope = WorkflowValue.NormalizeAllowedValues(WorkflowInstrumentInput.Text)?.Split('\n');
            var workflow = new LocalWorkflow(WorkflowNameInput.Text, WorkflowColumnInput.Text,
                WorkflowRequiredInput.IsChecked == true, scope?.FirstOrDefault(),
                WorkflowAllowedValuesInput.Text, columns.Length == 0 ? null : columns,
                scope is { Length: > 1 } ? string.Join("\n", scope.Skip(1)) : null);
            _workflows.Save(workflow, _originalWorkflowName);
            RefreshWorkflows();
            WorkflowsList.SelectedItem = _workflows.Items.Single(item => string.Equals(item.Name, workflow.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            StatusText.Text = "已保存本地工作流；未验证 CDS 自定义参数。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"保存工作流失败：{ex.Message}";
        }
    }

    private void AddWorkflowColumn_Click(object sender, RoutedEventArgs e) => _additionalColumns.Add(new WorkflowColumnEdit());

    private void RemoveWorkflowColumn_Click(object sender, RoutedEventArgs e)
    {
        if (AdditionalColumnsGrid.SelectedItem is WorkflowColumnEdit column) _additionalColumns.Remove(column);
        else StatusText.Text = "请先选择要删除的附加列。";
    }

    private void DeleteWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (WorkflowsList.SelectedItem is not LocalWorkflow workflow)
        {
            StatusText.Text = "请先选择要删除的工作流。";
            return;
        }
        if (MessageBox.Show(this, $"删除本地工作流“{workflow.Name}”？已有样品保留其工作流快照。",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _workflows.Remove(workflow.Name);
            RefreshWorkflows();
            NewWorkflow_Click(sender, e);
            StatusText.Text = "已删除本地工作流；已有样品不变。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"删除工作流失败：{ex.Message}";
        }
    }

    private void RefreshProfiles() => ProfilesList.ItemsSource = _profiles.Items;
    private void RefreshTemplates() => TemplatesList.ItemsSource = _templates.Items;
    private void RefreshMaps() => MapsList.ItemsSource = _maps.Items;
    private void RefreshWorkflows()
    {
        WorkflowsList.ItemsSource = _workflows.Items;
        TemplateWorkflowChoicesText.Text = _workflows.Items.Count == 0 ? "当前没有本地工作流。" :
            $"当前本地工作流：{string.Join("、", _workflows.Items.Select(item => item.Name))}";
    }

    public sealed class WorkflowColumnEdit
    {
        public string ColumnName { get; set; } = "";
        public bool Required { get; set; }
        public string AllowedValues { get; set; } = "";
    }
}
