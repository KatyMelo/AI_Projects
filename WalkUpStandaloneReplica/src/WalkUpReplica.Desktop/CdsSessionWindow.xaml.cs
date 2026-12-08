using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class CdsSessionWindow : Window
{
    private readonly SampleQueue _queue;
    private readonly QueuedSample? _sample;
    private QueuedSample? _observedSample;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private CdsBridgeClient? _bridge;
    private string? _instrumentId;
    private string? _projectId;
    private bool _busy;
    private bool _closing;
    private bool _sourcesAvailable;
    private bool _submitAttempted;
    private CdsStatusSnapshot? _latestStatus;
    private DateTimeOffset? _statusReceivedUtc;

    public CdsSessionWindow(SampleQueue queue, QueuedSample? sample, IReadOnlyList<InstrumentProfile> profiles)
    {
        InitializeComponent();
        _queue = queue;
        _sample = sample;
        _observedSample = sample;
        ProfileInput.ItemsSource = profiles;
        SampleSummary.Text = sample?.Status == DispatchStatus.Pending
            ? $"待处理样品：{sample.Sample.Name}；位置：{sample.Sample.Location}\n" +
              $"采集方法：{sample.Sample.AcquisitionMethod}\n结果路径：{sample.Sample.ResultPath}\n" +
              $"进样量：{sample.Sample.InjectionVolumeUl?.ToString() ?? "方法值（未验证）"}；本地优先级不会传给 CDS。"
            : sample is null ? "未选择本地样品。" :
              $"所选本地样品：{sample.Sample.Name}；本地状态：{sample.StatusLabel}；运行 ID：{sample.RemoteRunId?.ToString() ?? "未知"}。";
        _statusTimer.Tick += StatusTimer_Tick;
    }

    private void ProfileInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileInput.SelectedItem is not InstrumentProfile profile) return;
        InstrumentInput.Text = profile.InstrumentId;
        ProjectInput.Text = profile.ProjectId;
        StatusText.Text = "已填入本地配置；请确认当前连接地址、仪器和项目匹配。";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择编译的 32 位 CDS 原生桥接程序",
            Filter = "CDS 原生桥接程序|WalkUpReplica.NativeCds.Host.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true) HostPath.Text = dialog.FileName;
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is not null) return;
        if (string.IsNullOrWhiteSpace(ConnectionInput.Text) || string.IsNullOrWhiteSpace(UserInput.Text)
            || string.IsNullOrEmpty(PasswordInput.Password))
        {
            StatusText.Text = "请填写连接地址、用户名和密码。";
            return;
        }
        _busy = true;
        var request = new CdsBridgeRequest
        {
            Command = "authenticate", ConnectionString = ConnectionInput.Text.Trim(),
            UserName = UserInput.Text.Trim(), Password = PasswordInput.Password, Domain = DomainInput.Text.Trim()
        };
        PasswordInput.Clear();
        try
        {
            _bridge = CdsBridgeClient.Start(HostPath.Text);
            await _bridge.ExecuteAsync(request);
            UsersOutput.Text = "尚未查询当前会话。";
            GroupsOutput.Text = "尚未查询当前会话。";
            LoginButton.IsEnabled = false;
            ConnectButton.IsEnabled = true;
            StatusText.Text = "认证请求已返回成功；尚未连接仪器。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("认证失败", ex);
        }
        finally
        {
            request.Password = null;
            _busy = false;
            UpdateActionButtons();
        }
    }

    private async void Permissions_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null) return;
        _busy = true;
        UpdateActionButtons();
        PermissionsOutput.Text = "正在读取；结果尚未确认。";
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = "root-permissions" });
            if (response.RootPermissionKeys is null || response.RootPermissionKeys.Length > 5000 ||
                response.RootPermissionKeys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 1024))
                throw new InvalidDataException("原生桥接返回无效权限列表。");
            PermissionsOutput.Text = response.RootPermissionKeys.Length == 0
                ? "CDS 返回空的根范围权限列表。"
                : string.Join(Environment.NewLine, response.RootPermissionKeys.OrderBy(key => key, StringComparer.Ordinal));
            StatusText.Text = "已只读查询根范围权限；不能据此认定 WalkUp 管理员身份。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            PermissionsOutput.Text = "读取失败，权限未知。";
            await FailAndCloseAsync("权限查询失败", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void Roles_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null) return;
        _busy = true;
        UpdateActionButtons();
        RolesOutput.Text = "正在读取；结果尚未确认。";
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = "roles" });
            if (response.Roles is null || response.Roles.Length > 100 || response.Roles.Any(role =>
                role is null || role.Id is null || string.IsNullOrWhiteSpace(role.Name) || role.Name.Length > 256 ||
                role.PermissionKeys is null || role.PermissionKeys.Length > 250 ||
                role.PermissionKeys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 1024)))
                throw new InvalidDataException("原生桥接返回无效角色列表。");
            RolesOutput.Text = response.Roles.Length == 0 ? "CDS 返回空的角色列表。" :
                string.Join(Environment.NewLine + Environment.NewLine, response.Roles.OrderBy(role => role.Name, StringComparer.Ordinal)
                    .Select(role =>
                    {
                        var keys = role.PermissionKeys ?? throw new InvalidDataException("原生桥接返回无效角色权限。");
                        return $"{role.Name}（ID {role.Id}）\n" + (keys.Length == 0 ? "无权限键" :
                            string.Join(Environment.NewLine, keys.OrderBy(key => key, StringComparer.Ordinal)));
                    }));
            StatusText.Text = "已只读查询 CDS 角色；这不表示用户已被分配角色或拥有 WalkUp 管理权限。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            RolesOutput.Text = "读取失败，角色信息未知。";
            await FailAndCloseAsync("角色查询失败", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void Users_Click(object sender, RoutedEventArgs e) =>
        await ReadPrincipalsAsync("mapped-users", UsersOutput, false);

    private async void Groups_Click(object sender, RoutedEventArgs e) =>
        await ReadPrincipalsAsync("groups", GroupsOutput, true);

    private async Task ReadPrincipalsAsync(string command, TextBox output, bool groups)
    {
        if (_busy || _bridge is null) return;
        _busy = true;
        UpdateActionButtons();
        output.Text = "正在读取；结果尚未确认。";
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = command });
            var items = groups ? response.Groups : response.MappedUsers;
            if (items is null || items.Length > (groups ? 200 : 100) || items.Any(item =>
                item is null || item.Id is null || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 256 ||
                item.Domain?.Length > 256 || (groups ? item.Kind is not ("InternalGroup" or "MappedGroup") :
                    item.Kind != "MappedUser")) ||
                (groups && (items.Count(item => item.Kind == "InternalGroup") > 100 ||
                            items.Count(item => item.Kind == "MappedGroup") > 100)))
                throw new InvalidDataException("原生桥接返回无效用户或组列表。");
            output.Text = items.Length == 0 ? "CDS 返回空列表；不证明没有其他用户或组。" :
                string.Join(Environment.NewLine, items.OrderBy(item => item.Kind, StringComparer.Ordinal)
                    .ThenBy(item => item.Name, StringComparer.Ordinal)
                    .Select(item => $"{item.Kind} / {item.Domain ?? "未提供域"} / {item.Name}（ID {item.Id}）"));
            StatusText.Text = "只读查询已返回；未确认 WalkUp 组、成员、角色或权限分配。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            output.Text = "读取失败，信息未知。";
            await FailAndCloseAsync("用户或组查询失败", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null) return;
        var instrument = InstrumentInput.Text.Trim();
        var project = ProjectInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(instrument) || string.IsNullOrWhiteSpace(project))
        {
            StatusText.Text = "请填写仪器 ID 和项目 ID。";
            return;
        }
        if (MessageBox.Show(this, $"将连接仪器 {instrument}（项目 {project}）并请求控制权，可能影响其他用户。\n" +
                "请确认已获得仪器使用授权和安全测试窗口。继续？",
                "确认请求仪器控制权", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _busy = true;
        InstrumentInput.IsReadOnly = true;
        ProjectInput.IsReadOnly = true;
        ProfileInput.IsEnabled = false;
        UpdateActionButtons();
        try
        {
            await _bridge.ExecuteAsync(new CdsBridgeRequest
            {
                Command = "connect", InstrumentId = instrument, ProjectId = project, InitializationTimeoutSeconds = 30
            });
            _instrumentId = instrument;
            _projectId = project;
            if (_sample?.Status == DispatchStatus.Pending)
            {
                var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = "sources" });
                if (response.Sources is null || response.Sources.Any(source => source is null || string.IsNullOrWhiteSpace(source.Id)))
                    throw new InvalidDataException("CDS 返回无效的进样源列表。");
                SourceInput.ItemsSource = response.Sources.Select(source =>
                    new SourceOption(source, $"{source.DisplayName ?? source.Id} — {source.Id} / {source.DeviceId}")).ToArray();
                _sourcesAvailable = response.Sources.Length != 0;
            }
            ConnectButton.IsEnabled = false;
            StatusText.Text = "已请求控制权；未验证方法、位置或方法进样量。状态可能滞后，不能作为安全联锁。";
            if (_sample?.Status == DispatchStatus.Pending && !_sourcesAvailable)
                StatusText.Text += " CDS 未返回进样源，不能提交样品。";
            LiveStatusText.Text = "等待首次状态查询；当前状态未知。";
            _statusTimer.Start();
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("仪器连接或进样源读取失败", ex);
        }
        finally
        {
            if (_instrumentId is null)
            {
                InstrumentInput.IsReadOnly = false;
                ProjectInput.IsReadOnly = false;
                ProfileInput.IsEnabled = true;
            }
            _busy = false;
            UpdateActionButtons();
        }
    }

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null || _instrumentId is null || _projectId is null ||
            _sample is not { Status: DispatchStatus.Pending } selected || _submitAttempted) return;
        if (SourceInput.SelectedItem is not SourceOption source || string.IsNullOrWhiteSpace(FilenameInput.Text))
        {
            StatusText.Text = "请选择进样源并填写结果文件名。";
            return;
        }
        var details = new CdsDispatchDetails(_instrumentId, _projectId, source.Source.Id!,
            source.Source.DeviceId, FilenameInput.Text.Trim());
        var sample = selected.Sample;
        var confirmation = $"将向 CDS 提交以下单次运行，可能启动真实采集：\n\n" +
            $"仪器：{details.InstrumentId}\n项目：{details.ProjectId}\n进样源：{source.Label}\n" +
            $"样品：{sample.Name}\n位置：{sample.Location}\n方法：{sample.AcquisitionMethod}\n" +
            $"方法的本地仪器 ID 范围：{sample.MethodInstrumentIds?.Replace("\n", "、") ?? "不限"}\n" +
            $"方法的本地工作流范围：{sample.MethodWorkflowNames?.Replace("\n", "、") ?? "不限"}\n" +
            $"结果路径：{sample.ResultPath}\n结果文件名：{details.ResultFilename}\n" +
            $"进样量：{sample.InjectionVolumeUl?.ToString() ?? "使用方法值（本程序未验证）"}\n" +
            $"描述：{sample.Description}\n提交者：{sample.Operator}（仅保存在本地，不传给 CDS）\n\n" +
            (sample.Workflow is null ? "未使用本地工作流。\n\n" :
                $"工作流：{sample.Workflow.WorkflowName}；文本自定义参数：\n" +
                string.Join("\n", sample.Workflow.Columns().Select(column =>
                    $"{column.ColumnName} = {(string.IsNullOrWhiteSpace(column.Value) ? "留空（不会传送）" : column.Value)}")) + "\n" +
                $"工作流仪器范围：{sample.Workflow.InstrumentId ?? "不限"}" +
                $"{(sample.Workflow.AdditionalInstrumentIds is null ? "" : "、" + sample.Workflow.AdditionalInstrumentIds.Replace("\n", "、"))}\n" +
                "请确认目标 CDS 项目存在同名文本参数；兼容性未经实机验证。\n\n") +
            "请确认样品、方法、实际位置、权限及安全条件。结果未知时必须在 CDS 核对，不能重试。继续？";
        _busy = true;
        UpdateActionButtons();
        if (MessageBox.Show(this, confirmation, "确认真实送样", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _busy = false;
            UpdateActionButtons();
            return;
        }
        _submitAttempted = true;
        LiveStatusText.Text = "提交处理中；当前状态未知。";
        try
        {
            var dispatcher = new SampleDispatcher(_queue, new CdsBridgeAdapter(_bridge, details));
            await dispatcher.DispatchAsync(selected.Id, sample, details, CancellationToken.None);
            var item = _queue.Samples.Single(entry => entry.Id == selected.Id);
            _observedSample = item;
            StatusText.Text = $"CDS 返回运行 ID：{item.RemoteRunId}；这不代表采集成功。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("提交未完成", ex);
            StatusText.Text += " 若已开始提交，请勿重试并在 CDS 核对。";
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void MethodStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null || _instrumentId is null || _submitAttempted ||
            _sample is not { Status: DispatchStatus.Pending } selected) return;
        var method = selected.Sample.AcquisitionMethod;
        _busy = true;
        UpdateActionButtons();
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest
            {
                Command = "method-status", AcquisitionMethod = method
            });
            if (response.MethodCanLoad is not bool canLoad || response.MethodCanSave is not bool canSave)
                throw new InvalidDataException("原生桥接未返回完整方法状态。");
            StatusText.Text = $"方法 {method}：SDK CanLoadMethod = {canLoad}，CanSaveMethod = {canSave}。" +
                "此结果不证明方法可安全运行或授权不变；未显示 SDK 详细信息。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("方法状态查询失败，结果未知", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void ValidateLocation_Click(object sender, RoutedEventArgs e) => await ValidateSampleAsync(false);

    private async void ValidateVolume_Click(object sender, RoutedEventArgs e) => await ValidateSampleAsync(true);

    private async Task ValidateSampleAsync(bool volume)
    {
        if (_busy || _bridge is null || _instrumentId is null || _submitAttempted ||
            _sample is not { Status: DispatchStatus.Pending } selected) return;
        if (SourceInput.SelectedItem is not SourceOption source)
        {
            StatusText.Text = "请先选择进样源。";
            return;
        }
        if (volume && selected.Sample.InjectionVolumeUl is null)
        {
            StatusText.Text = "样品使用方法进样量，无法通过此入口校验。";
            return;
        }
        var location = selected.Sample.Location;
        _busy = true;
        UpdateActionButtons();
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest
            {
                Command = volume ? "validate-volume" : "validate-location", SourceId = source.Source.Id,
                DeviceId = source.Source.DeviceId, SampleLocation = location,
                AcquisitionMethod = volume ? selected.Sample.AcquisitionMethod : null,
                InjectionVolumeUl = volume ? (double?)selected.Sample.InjectionVolumeUl : null
            });
            var result = volume ? response.VolumeValid : response.LocationValid;
            if (result is not bool valid)
                throw new InvalidDataException("原生桥接未返回校验结果。");
            var subject = volume
                ? $"位置 {location}、进样量 {selected.Sample.InjectionVolumeUl} μL（方法 {selected.Sample.AcquisitionMethod}）"
                : $"位置 {location}";
            StatusText.Text = $"进样源 {source.Label}、{subject}：CDS 校验{(valid ? "通过" : "未通过")}。" +
                "此结果不证明位置空闲、样品已放置或运行安全；未显示 SDK 详细信息。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("CDS 校验失败，结果未知", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void StatusTimer_Tick(object? sender, EventArgs e)
    {
        if (_busy || _closing || _bridge is null || _instrumentId is null) return;
        _busy = true;
        UpdateActionButtons();
        LiveStatusText.Text += "\n正在刷新；先前状态可能已过期。";
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = "status" });
            var status = CdsStatusSnapshot.FromResponse(response);
            _latestStatus = status;
            _statusReceivedUtc = DateTimeOffset.UtcNow;
            var resultPaths = status.LastRunCreatedResultPaths is null ? "未提供" :
                status.LastRunCreatedResultPaths.Count == 0 ? "空列表" :
                string.Join("；", status.LastRunCreatedResultPaths.Select(DisplayEventValue));
            var run = status.LastRunId is Guid id
                ? $"最近运行记录变更：{id} / {status.LastRunStatus}，本机接收时间 {status.LastRunChangeUtc:O}\n" +
                    $"SDK 样品名：{DisplayEventValue(status.LastRunSampleName)}；位置：{DisplayEventValue(status.LastRunLocation)}\n" +
                    $"SDK ResultFilePath：{DisplayEventValue(status.LastRunResultFilePath)}\n" +
                    $"SDK CreatedResultPaths：{resultPaths}（均未核实文件是否存在）"
                : "尚未接收到运行记录变更事件；不代表没有运行。";
            var queue = status.LastQueueStatus is not null
                ? $"最近队列状态事件：{status.LastQueueStatus}，本机接收时间 {status.LastQueueStatusUtc:O}"
                : "尚未接收到队列状态事件（旧桥接可能不支持）；队列状态未知。";
            var change = status.LastQueueChangeAction is not null
                ? $"最近队列变更事件：{status.LastQueueChangeAction}，" +
                    $"{(status.LastQueueChangeCount is int count ? $"涉及 {count} 条记录" : "记录数量未提供")}，本机接收时间 {status.LastQueueChangeUtc:O}"
                : "尚未接收到队列集合变更事件（旧桥接可能不支持）。";
            var sampleEvent = status.FindEventForSample(_observedSample, _instrumentId, _projectId);
            var association = _observedSample is null ? "未选择本地样品。" :
                sampleEvent is null ? "无法将可用事件关联到所选本地样品；样品运行状态未知。" :
                $"所选样品的运行 ID 匹配可用事件：{sampleEvent.RunId} / {sampleEvent.Status}，本机接收时间 {sampleEvent.ReceivedUtc:O}。" +
                "仅匹配仪器、项目和运行 ID，连接服务器尚须人工核对。";
            RecentEventsText.Text = status.RecentRunEvents is null ? "桥接未提供事件历史；历史未知。" :
                status.RecentRunEvents.Count == 0 ? "本会话尚未收到运行记录事件；不代表没有运行。" :
                string.Join(Environment.NewLine, status.RecentRunEvents.Reverse().Select(item =>
                    $"{item.RunId} / {item.Status} / 本机接收时间 {item.ReceivedUtc:O}\n" +
                    (item.DetailsObserved == true
                        ? $"  样品名：{DisplayEventValue(item.SampleName)}；位置：{DisplayEventValue(item.Location)}\n" +
                          $"  ResultFilePath：{DisplayEventValue(item.ResultFilePath)}\n" +
                          $"  CreatedResultPaths：{(item.CreatedResultPaths is null ? "未提供" : item.CreatedResultPaths.Count == 0 ? "空列表" : string.Join("；", item.CreatedResultPaths.Select(DisplayEventValue)))}"
                        : "  桥接未提供此事件的详情。")));
            LiveStatusText.Text = $"SDK 仪器状态：{InstrumentStateLabel(status.InstrumentState)}；查询接收时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n" +
                $"{run}\n{queue}\n{change}\n{association}\n状态可能滞后；最近变更不一定是当前运行，事件不代表完整队列或采集成功。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("状态刷新失败", ex);
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private void ExportEvents_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null || _instrumentId is null || _projectId is null ||
            _latestStatus?.RecentRunEvents is null || _statusReceivedUtc is not DateTimeOffset received) return;
        var snapshot = _latestStatus;
        var instrument = _instrumentId;
        var project = _projectId;
        _busy = true;
        UpdateActionButtons();
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出本会话运行事件（不是完整队列或结果报告）",
                Filter = "JSON 文件 (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;
            if (MessageBox.Show(this, "文件可能包含仪器、项目、样品及结果路径信息，未加密。请确认保存位置符合实验室要求。\n" +
                    $"状态快照本机接收时间：{received:O}，可能已经过期。\n" +
                    "只导出本会话收到的有限事件，不包含服务器地址，也不是完整队列或结果报告。继续？",
                    "确认导出事件", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            CdsEventLogExporter.WriteNew(dialog.FileName, snapshot, instrument, project, received);
            StatusText.Text = "已导出有限事件；没有覆盖现有文件，也未验证结果文件。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
        {
            StatusText.Text = $"事件导出失败：{ex.Message}";
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _bridge is null || _instrumentId is null || _projectId is null) return;
        var warning = $"将请求停止仪器 {_instrumentId}（项目 {_projectId}）在执行时的当前单次运行或序列运行。\n\n" +
            "当前运行可能在确认后变化，也可能属于其他用户；此操作不按本地所选样品或运行 ID 定位。\n" +
            "它不是紧急停止装置，可能影响样品和仪器。请确认授权、实际运行和安全条件。\n\n" +
            "若响应丢失，结果未知；请先在 CDS 核对，不要直接重试。继续？";
        _busy = true;
        UpdateActionButtons();
        if (MessageBox.Show(this, warning, "确认停止当前运行", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _busy = false;
            UpdateActionButtons();
            return;
        }
        LiveStatusText.Text = "停止请求处理中；当前状态未知。";
        try
        {
            var response = await _bridge.ExecuteAsync(new CdsBridgeRequest { Command = "abort-current" });
            var receipt = CdsAbortReceipt.FromResponse(response);
            var id = receipt.RunId is Guid runId ? runId.ToString() : "未提供";
            var prefix = receipt.Accepted
                ? "CDS 已接受停止请求"
                : "CDS 未确认接受停止请求";
            StatusText.Text = $"{prefix}：代码 {receipt.ResultCode}，运行 ID {id}，报告错误：{(receipt.HasErrors ? "是" : "否")}。" +
                "这不证明采集已停止；请在 CDS 核对。";
            LiveStatusText.Text = "等待下一次状态刷新；当前状态未知。";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await FailAndCloseAsync("停止结果未知", ex);
            StatusText.Text += " 请求可能已发送；请在 CDS 核对，不要直接重试。";
        }
        finally { _busy = false; UpdateActionButtons(); }
    }

    private void UpdateActionButtons()
    {
        var connected = !_busy && !_closing && _bridge is not null && _instrumentId is not null && _projectId is not null;
        PermissionsButton.IsEnabled = !_busy && !_closing && _bridge is not null;
        RolesButton.IsEnabled = !_busy && !_closing && _bridge is not null;
        UsersButton.IsEnabled = !_busy && !_closing && _bridge is not null;
        GroupsButton.IsEnabled = !_busy && !_closing && _bridge is not null;
        StopButton.IsEnabled = connected;
        MethodStatusButton.IsEnabled = connected && _sample?.Status == DispatchStatus.Pending && !_submitAttempted;
        ExportEventsButton.IsEnabled = connected && _latestStatus?.RecentRunEvents is not null && _statusReceivedUtc is not null;
        ValidateLocationButton.IsEnabled = connected && _sample?.Status == DispatchStatus.Pending && _sourcesAvailable && !_submitAttempted;
        ValidateVolumeButton.IsEnabled = connected && _sample?.Status == DispatchStatus.Pending &&
            _sample.Sample.InjectionVolumeUl is not null && _sourcesAvailable && !_submitAttempted;
        SubmitButton.IsEnabled = connected && _sample?.Status == DispatchStatus.Pending && _sourcesAvailable && !_submitAttempted;
    }

    private static string InstrumentStateLabel(string state) => state switch
    {
        "Offline" => "离线 (Offline)",
        "Unknown" => "未知 (Unknown)",
        "Error" => "故障 (Error)",
        "Run" => "运行中 (Run)",
        "Injecting" => "进样中 (Injecting)",
        "PostRun" => "运行后 (PostRun)",
        "PreRun" => "运行前 (PreRun)",
        "NotReady" => "未就绪 (NotReady)",
        "Standby" => "待机 (Standby)",
        "Idle" => "空闲 (Idle)",
        "Tune" => "调谐 (Tune)",
        _ => state
    };

    private static string DisplayEventValue(string? value) => string.IsNullOrEmpty(value) ? "未提供" : value;

    private async Task FailAndCloseAsync(string action, Exception error)
    {
        StatusText.Text = $"{action}：{error.Message}";
        UsersOutput.Text = "会话失效；用户信息未知。";
        GroupsOutput.Text = "会话失效；组信息未知。";
        LiveStatusText.Text = "连接失效；仪器及运行状态未知，必须在 CDS 核对。";
        RecentEventsText.Text = "连接失效；事件历史不可用。";
        _latestStatus = null;
        _statusReceivedUtc = null;
        _statusTimer.Stop();
        var bridge = _bridge;
        _bridge = null;
        ConnectButton.IsEnabled = false;
        SubmitButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        if (bridge is not null)
        {
            try { await bridge.DisposeAsync(); }
            catch (Exception cleanup) when (IsOperationError(cleanup))
            {
                StatusText.Text += $" 会话关闭失败：{cleanup.Message}";
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_busy)
        {
            StatusText.Text = "操作仍在进行，不能关闭；CDS 结果未核对时不要重试。";
            return;
        }
        _busy = true;
        _statusTimer.Stop();
        if (_bridge is not null)
        {
            try { await _bridge.DisposeAsync(); }
            catch (Exception ex) when (IsOperationError(ex))
            {
                MessageBox.Show(this, $"无法确认 CDS 会话已关闭：{ex.Message}", "关闭失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _bridge = null;
        }
        _closing = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    private static bool IsOperationError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or JsonException or Win32Exception or AggregateException or OperationCanceledException;

    private sealed record SourceOption(CdsBridgeSource Source, string Label);
}
