using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Agilent.OpenLAB.Acquisition.AutomationCore;
using Agilent.OpenLAB.Acquisition.AutomationInstrument;
using WalkUpReplica.Core;

namespace WalkUpReplica.NativeCds
{
    internal interface ICdsInstrumentControl : IDisposable
    {
        event EventHandler<AppIntializedEventArgs> Initialized;
        event EventHandler Disconnected;
        event EventHandler<RunRecordChangedEventArgs> RunRecordChanged;
        event EventHandler<RunQueueStatusChangedEventArgs> RunQueueStatusChanged;
        event EventHandler<RunRecordCollectionChangedEventArgs> RunRecordCollectionChanged;
        bool IsConnected { get; }
        InstrumentState CurrentInstrumentState { get; }
        bool EstablishConnection(string connectionString, string userTicket, string instrumentId, string projectId);
        bool CanTakeInstrumentControl();
        TakeControlReturnCode TakeInstrumentControl();
        IEnumerable<InjectionSource> InjectionSources { get; }
        bool ValidateSampleLocation(InjectionSource source, string location, out string error);
        bool ValidateInjectionVolume(InjectionSource source, double volume, string location, string method, out string error);
        MethodStatusResult CheckAcquisitionMethodStatus(string method);
        RunSubmissionResult SubmitSingleRun(SingleRunParams parameters);
        AbortRunResult AbortCurrentSingleOrSequenceRun();
        void Disconnect();
    }

    public sealed class CdsInstrumentSession : IDisposable
    {
        private readonly ICdsInstrumentControl control;
        private readonly object operationGate = new object();
        private readonly object eventGate = new object();
        private readonly ManualResetEvent initialized = new ManualResetEvent(false);
        private readonly ManualResetEvent disconnected = new ManualResetEvent(false);
        private bool disposed;
        private bool connected;
        private string userTicket;
        private Guid? lastRunId;
        private string lastRunStatus;
        private string lastRunChangeUtc;
        private string lastRunSampleName;
        private string lastRunLocation;
        private string lastRunResultFilePath;
        private string[] lastRunCreatedResultPaths;
        private bool invalidRunEvent;
        private readonly Queue<CdsBridgeRunEvent> recentRunEvents = new Queue<CdsBridgeRunEvent>();
        private string lastQueueStatus;
        private string lastQueueStatusUtc;
        private bool invalidQueueEvent;
        private string lastQueueChangeAction;
        private int? lastQueueChangeCount;
        private string lastQueueChangeUtc;
        private bool invalidQueueChange;

        public CdsInstrumentSession() : this(new CdsInstrumentControl()) { }

        internal CdsInstrumentSession(ICdsInstrumentControl control)
        {
            if (control == null) throw new ArgumentNullException("control");
            this.control = control;
            control.Initialized += OnInitialized;
            control.Disconnected += OnDisconnected;
            control.RunRecordChanged += OnRunRecordChanged;
            control.RunQueueStatusChanged += OnRunQueueStatusChanged;
            control.RunRecordCollectionChanged += OnRunRecordCollectionChanged;
        }

        public void ConnectAndTakeControl(string connectionString, string userTicket, string instrumentId,
            string projectId, TimeSpan initializationTimeout)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(userTicket) ||
                string.IsNullOrWhiteSpace(instrumentId) || string.IsNullOrWhiteSpace(projectId))
                throw new ArgumentException("连接地址、用户票据、仪器 ID 和项目 ID 均为必填。");
            if (initializationTimeout <= TimeSpan.Zero || initializationTimeout.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException("initializationTimeout");

            lock (operationGate)
            {
                EnsureUsable();
                if (connected) throw new InvalidOperationException("已经连接仪器。");
                try
                {
                    if (!control.EstablishConnection(connectionString, userTicket, instrumentId, projectId))
                        throw new InvalidOperationException("CDS 仪器连接失败。");
                    var signaled = WaitHandle.WaitAny(new WaitHandle[] { disconnected, initialized }, initializationTimeout);
                    if (signaled == 0) throw new InvalidOperationException("CDS 仪器在初始化时断开。");
                    if (signaled == WaitHandle.WaitTimeout) throw new TimeoutException("等待 CDS 仪器初始化超时。");
                    if (disconnected.WaitOne(0) || !control.IsConnected)
                        throw new InvalidOperationException("CDS 仪器已断开。");
                    if (!control.CanTakeInstrumentControl())
                        throw new InvalidOperationException("当前无法获取仪器控制权。");
                    var result = control.TakeInstrumentControl();
                    if (result != TakeControlReturnCode.OK && result != TakeControlReturnCode.AlreadyHaveControl)
                        throw new InvalidOperationException("获取仪器控制权失败：" + result);
                    if (disconnected.WaitOne(0) || !control.IsConnected)
                        throw new InvalidOperationException("获取控制权后仪器已断开。");
                    this.userTicket = userTicket;
                    connected = true;
                }
                catch (Exception failure)
                {
                    try { CloseCore(); }
                    catch (Exception cleanupFailure)
                    {
                        throw new AggregateException("连接失败且清理仪器连接失败。", failure, cleanupFailure);
                    }
                    throw;
                }
            }
        }

        public InjectionSource[] GetInjectionSources()
        {
            lock (operationGate)
            {
                EnsureConnected();
                var sources = control.InjectionSources;
                if (sources == null) throw new InvalidOperationException("CDS 未返回进样源。");
                var items = sources.ToArray();
                if (items.Any(source => source == null || string.IsNullOrWhiteSpace(source.Id)))
                    throw new InvalidOperationException("CDS 返回无效进样源。");
                return items;
            }
        }

        public Guid Submit(CdsSingleRunRequest request)
        {
            lock (operationGate)
            {
                EnsureConnected();
                if (request == null) throw new ArgumentNullException("request");
                if (request.UserTicket != null && !string.Equals(request.UserTicket, userTicket, StringComparison.Ordinal))
                    throw new ArgumentException("样品票据与当前连接不一致。");
                if (request.InjectionSource == null || string.IsNullOrWhiteSpace(request.InjectionSource.Id))
                    throw new ArgumentException("请选择当前仪器的进样源。");
                var source = ResolveSource(request.InjectionSource.Id, request.InjectionSource.DeviceId);

                var current = new CdsSingleRunRequest
                {
                    SampleName = request.SampleName,
                    SampleLocation = request.SampleLocation,
                    AcquisitionMethod = request.AcquisitionMethod,
                    ResultPath = request.ResultPath,
                    ResultFilename = request.ResultFilename,
                    Description = request.Description,
                    CustomColumnName = request.CustomColumnName,
                    CustomColumnValue = request.CustomColumnValue,
                    AdditionalCustomParameters = request.AdditionalCustomParameters,
                    InjectionVolumeUl = request.InjectionVolumeUl,
                    UserTicket = userTicket,
                    InjectionSource = source
                };
                CdsSingleRunSubmitter.CreateParameters(current);
                if (current.InjectionVolumeUl.HasValue)
                {
                    string error;
                    if (!control.ValidateInjectionVolume(current.InjectionSource, current.InjectionVolumeUl.Value,
                        current.SampleLocation, current.AcquisitionMethod, out error))
                        throw new InvalidOperationException("CDS 进样量校验失败：" +
                            (string.IsNullOrWhiteSpace(error) ? "无错误详情" : error.Replace(userTicket, "[票据已隐藏]")));
                }
                EnsureConnected();
                return new CdsSingleRunSubmitter(control.SubmitSingleRun).Submit(current);
            }
        }

        internal bool ValidateLocation(string sourceId, string deviceId, string location)
        {
            lock (operationGate)
            {
                EnsureConnected();
                if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(location))
                    throw new ArgumentException("进样源 ID 和样品位置均为必填。");
                var source = ResolveSource(sourceId, deviceId);
                string error;
                var valid = control.ValidateSampleLocation(source, location, out error);
                EnsureConnected();
                return valid;
            }
        }

        internal bool ValidateVolume(string sourceId, string deviceId, string location, string method, double volume)
        {
            lock (operationGate)
            {
                EnsureConnected();
                if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(location) ||
                    string.IsNullOrWhiteSpace(method) || double.IsNaN(volume) || double.IsInfinity(volume) || volume <= 0)
                    throw new ArgumentException("进样源、位置、方法和有效进样量均为必填。");
                var source = ResolveSource(sourceId, deviceId);
                string error;
                var valid = control.ValidateInjectionVolume(source, volume, location, method, out error);
                EnsureConnected();
                return valid;
            }
        }

        internal MethodStatusResult GetMethodStatus(string method)
        {
            lock (operationGate)
            {
                EnsureConnected();
                if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("采集方法路径不能为空。");
                var result = control.CheckAcquisitionMethodStatus(method);
                EnsureConnected();
                if (result == null) throw new InvalidOperationException("CDS 未返回方法状态。");
                return result;
            }
        }

        private InjectionSource ResolveSource(string sourceId, string deviceId)
        {
            var sources = GetInjectionSources().Where(source =>
                string.Equals(source.Id, sourceId, StringComparison.Ordinal) &&
                string.Equals(source.DeviceId, deviceId, StringComparison.Ordinal)).ToArray();
            if (sources.Length != 1) throw new InvalidOperationException("所选进样源不属于当前仪器或无法唯一确定。");
            return sources[0];
        }

        internal CdsLiveStatus GetStatus()
        {
            lock (operationGate)
            {
                EnsureConnected();
                var state = control.CurrentInstrumentState.ToString();
                EnsureConnected();
                lock (eventGate)
                {
                    if (invalidRunEvent) throw new InvalidOperationException("CDS 运行记录事件无效。");
                    if (invalidQueueEvent) throw new InvalidOperationException("CDS 队列状态事件无效。");
                    if (invalidQueueChange) throw new InvalidOperationException("CDS 队列变更事件无效。");
                    return new CdsLiveStatus
                    {
                        InstrumentState = state,
                        LastRunId = lastRunId,
                        LastRunStatus = lastRunStatus,
                        LastRunChangeUtc = lastRunChangeUtc,
                        LastRunSampleName = lastRunSampleName,
                        LastRunLocation = lastRunLocation,
                        LastRunResultFilePath = lastRunResultFilePath,
                        LastRunCreatedResultPaths = lastRunCreatedResultPaths,
                        RecentRunEvents = recentRunEvents.ToArray(),
                        LastQueueStatus = lastQueueStatus,
                        LastQueueStatusUtc = lastQueueStatusUtc,
                        LastQueueChangeAction = lastQueueChangeAction,
                        LastQueueChangeCount = lastQueueChangeCount,
                        LastQueueChangeUtc = lastQueueChangeUtc
                    };
                }
            }
        }

        internal CdsAbortOutcome AbortCurrentRun()
        {
            lock (operationGate)
            {
                EnsureConnected();
                var result = control.AbortCurrentSingleOrSequenceRun();
                if (result == null || result.AllErrorMessages == null)
                    throw new InvalidOperationException("CDS 未返回完整停止结果；必须核对当前运行。");
                return new CdsAbortOutcome
                {
                    Code = result.ResultCode.ToString(),
                    RunId = result.RunId == Guid.Empty ? (Guid?)null : result.RunId,
                    HasErrors = result.AllErrorMessages.Any()
                };
            }
        }

        private void EnsureUsable()
        {
            if (disposed) throw new ObjectDisposedException("CdsInstrumentSession");
        }

        private void EnsureConnected()
        {
            EnsureUsable();
            if (!connected || disconnected.WaitOne(0) || !control.IsConnected)
                throw new InvalidOperationException("CDS 仪器未连接或已断开；请核对仪器状态。");
        }

        private void OnInitialized(object sender, AppIntializedEventArgs args)
        {
            lock (eventGate) { if (!disposed && args != null && args.Data != null) initialized.Set(); }
        }

        private void OnDisconnected(object sender, EventArgs args)
        {
            lock (eventGate) { if (!disposed) disconnected.Set(); }
        }

        private void OnRunRecordChanged(object sender, RunRecordChangedEventArgs args)
        {
            lock (eventGate)
            {
                if (disposed) return;
                if (args == null || args.UpdatedRecord == null || args.UpdatedRecord.Id == Guid.Empty)
                {
                    invalidRunEvent = true;
                    return;
                }
                var name = args.UpdatedRecord.SampleName;
                var location = args.UpdatedRecord.Location;
                var resultPath = args.UpdatedRecord.ResultFilePath;
                var resultPaths = args.UpdatedRecord.CreatedResultPaths;
                if ((name != null && name.Length > 256) || (location != null && location.Length > 256) ||
                    (resultPath != null && resultPath.Length > 4096) ||
                    (resultPaths != null && resultPaths.Count > 20))
                {
                    invalidRunEvent = true;
                    return;
                }
                var copiedPaths = resultPaths == null ? null : resultPaths.ToArray();
                if ((resultPath == null ? 0 : resultPath.Length) +
                    (copiedPaths == null ? 0 : copiedPaths.Sum(path => path == null ? 0L : path.Length)) > 4096)
                {
                    invalidRunEvent = true;
                    return;
                }
                lastRunId = args.UpdatedRecord.Id;
                lastRunStatus = args.UpdatedRecord.Status.ToString();
                lastRunChangeUtc = DateTime.UtcNow.ToString("o");
                lastRunSampleName = name;
                lastRunLocation = location;
                lastRunResultFilePath = resultPath;
                lastRunCreatedResultPaths = copiedPaths;
                if (recentRunEvents.Count == 20) recentRunEvents.Dequeue();
                recentRunEvents.Enqueue(new CdsBridgeRunEvent
                {
                    RunId = lastRunId, Status = lastRunStatus, ReceivedUtc = lastRunChangeUtc,
                    DetailsObserved = true, SampleName = name, Location = location, ResultFilePath = resultPath,
                    CreatedResultPaths = copiedPaths
                });
            }
        }

        private void OnRunQueueStatusChanged(object sender, RunQueueStatusChangedEventArgs args)
        {
            lock (eventGate)
            {
                if (disposed) return;
                if (args == null) { invalidQueueEvent = true; return; }
                lastQueueStatus = args.RunQueueStatus.ToString();
                lastQueueStatusUtc = DateTime.UtcNow.ToString("o");
            }
        }

        private void OnRunRecordCollectionChanged(object sender, RunRecordCollectionChangedEventArgs args)
        {
            lock (eventGate)
            {
                if (disposed) return;
                if (args == null)
                {
                    invalidQueueChange = true;
                    return;
                }
                int? count = args.RunRecords == null ? (int?)null : args.RunRecords.Count;
                if (count < 0 || count > 100000) { invalidQueueChange = true; return; }
                lastQueueChangeAction = args.ChangedAction.ToString();
                lastQueueChangeCount = count;
                lastQueueChangeUtc = DateTime.UtcNow.ToString("o");
            }
        }

        public void Dispose()
        {
            lock (operationGate) { if (!disposed) CloseCore(); }
        }

        private void CloseCore()
        {
            connected = false;
            userTicket = null;
            Exception failure = null;
            try
            {
                if (control.IsConnected)
                {
                    control.Disconnect();
                    if (control.IsConnected) throw new InvalidOperationException("CDS 仍报告仪器已连接。");
                }
            }
            catch (Exception ex) { failure = ex; }
            try { control.Dispose(); }
            catch (Exception ex) { failure = failure == null ? ex : new AggregateException(failure, ex); }
            lock (eventGate)
            {
                disposed = true;
                control.Initialized -= OnInitialized;
                control.Disconnected -= OnDisconnected;
                control.RunRecordChanged -= OnRunRecordChanged;
                control.RunQueueStatusChanged -= OnRunQueueStatusChanged;
                control.RunRecordCollectionChanged -= OnRunRecordCollectionChanged;
                initialized.Dispose();
                disconnected.Dispose();
            }
            if (failure != null) throw new InvalidOperationException("无法确认 CDS 仪器连接已关闭。", failure);
        }
    }

    internal sealed class CdsLiveStatus
    {
        public string InstrumentState;
        public Guid? LastRunId;
        public string LastRunStatus;
        public string LastRunChangeUtc;
        public string LastRunSampleName;
        public string LastRunLocation;
        public string LastRunResultFilePath;
        public string[] LastRunCreatedResultPaths;
        public CdsBridgeRunEvent[] RecentRunEvents;
        public string LastQueueStatus;
        public string LastQueueStatusUtc;
        public string LastQueueChangeAction;
        public int? LastQueueChangeCount;
        public string LastQueueChangeUtc;
    }

    internal sealed class CdsAbortOutcome
    {
        public string Code;
        public Guid? RunId;
        public bool HasErrors;
    }

    internal sealed class CdsInstrumentControl : ICdsInstrumentControl
    {
        private readonly InstrumentController controller = new InstrumentController();
        private ITakeControl ownership;
        public event EventHandler<AppIntializedEventArgs> Initialized;
        public event EventHandler Disconnected;
        public event EventHandler<RunRecordChangedEventArgs> RunRecordChanged;
        public event EventHandler<RunQueueStatusChangedEventArgs> RunQueueStatusChanged;
        public event EventHandler<RunRecordCollectionChangedEventArgs> RunRecordCollectionChanged;

        public CdsInstrumentControl()
        {
            controller.AppInitialized += OnInitialized;
            controller.DisconnectEvent += OnDisconnected;
            controller.RunRecordChanged += OnRunRecordChanged;
            controller.RunQueueStatusChanged += OnRunQueueStatusChanged;
            controller.RunRecordCollectionChanged += OnRunRecordCollectionChanged;
        }

        public bool IsConnected { get { return controller.IsConnected; } }
        public InstrumentState CurrentInstrumentState { get { return controller.CurrentInstrumentState; } }
        public IEnumerable<InjectionSource> InjectionSources { get { return controller.InjectionSources; } }
        public bool EstablishConnection(string connectionString, string userTicket, string instrumentId, string projectId)
        {
            return controller.EstablishConnection(connectionString, userTicket, instrumentId, projectId);
        }
        public bool CanTakeInstrumentControl() { return controller.CanTakeInstrumentControl(); }
        public TakeControlReturnCode TakeInstrumentControl()
        {
            ownership = controller.TakeInstrumentControl();
            if (ownership == null) throw new InvalidOperationException("CDS 未返回控制权结果。");
            return ownership.TakeControlReturnCode;
        }
        public bool ValidateSampleLocation(InjectionSource source, string location, out string error)
        {
            return controller.ValidateSampleLocation(source, location, out error);
        }
        public bool ValidateInjectionVolume(InjectionSource source, double volume, string location, string method, out string error)
        {
            return controller.ValidateInjectionVolume(source, volume, location, method, out error);
        }
        public MethodStatusResult CheckAcquisitionMethodStatus(string method)
        {
            return controller.CheckAcquisitionMethodStatus(method);
        }
        public RunSubmissionResult SubmitSingleRun(SingleRunParams parameters) { return controller.SubmitSingleRun(parameters); }
        public AbortRunResult AbortCurrentSingleOrSequenceRun() { return controller.AbortCurrentSingleOrSequenceRun(); }
        public void Disconnect() { controller.Disconnect(); }
        public void Dispose()
        {
            controller.AppInitialized -= OnInitialized;
            controller.DisconnectEvent -= OnDisconnected;
            controller.RunRecordChanged -= OnRunRecordChanged;
            controller.RunQueueStatusChanged -= OnRunQueueStatusChanged;
            controller.RunRecordCollectionChanged -= OnRunRecordCollectionChanged;
            controller.Dispose();
            ownership = null;
        }
        private void OnInitialized(object sender, AppIntializedEventArgs args)
        {
            var handler = Initialized;
            if (handler != null) handler(this, args);
        }
        private void OnDisconnected(object sender, EventArgs args)
        {
            var handler = Disconnected;
            if (handler != null) handler(this, EventArgs.Empty);
        }
        private void OnRunRecordChanged(object sender, RunRecordChangedEventArgs args)
        {
            var handler = RunRecordChanged;
            if (handler != null) handler(this, args);
        }
        private void OnRunQueueStatusChanged(object sender, RunQueueStatusChangedEventArgs args)
        {
            var handler = RunQueueStatusChanged;
            if (handler != null) handler(this, args);
        }
        private void OnRunRecordCollectionChanged(object sender, RunRecordCollectionChangedEventArgs args)
        {
            var handler = RunRecordCollectionChanged;
            if (handler != null) handler(this, args);
        }
    }
}
