using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Agilent.OpenLAB.Acquisition.AutomationCore;
using WalkUpReplica.Core;

namespace WalkUpReplica.NativeCds
{
    internal sealed class CdsBridgeEngine : IDisposable
    {
        private readonly Func<string, string, string, string, CdsIdentitySession> authenticate;
        private CdsIdentitySession identity;
        private CdsInstrumentSession instrument;

        public CdsBridgeEngine() : this(CdsIdentitySession.Authenticate) { }
        internal CdsBridgeEngine(Func<string, string, string, string, CdsIdentitySession> authenticate)
        {
            this.authenticate = authenticate;
        }

        public CdsBridgeResponse Handle(CdsBridgeRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.RequestId))
                throw new ArgumentException("请求缺少标识。");
            var response = new CdsBridgeResponse { RequestId = request.RequestId, Ok = true };
            switch (request.Command)
            {
                case "capabilities":
                    response.SupportsCustomTextParameter = true;
                    response.SupportsMultipleCustomTextParameters = true;
                    break;
                case "root-permissions":
                    if (identity == null) throw new InvalidOperationException("请先认证。");
                    response.RootPermissionKeys = identity.GetRootPermissionKeys();
                    break;
                case "roles":
                    if (identity == null) throw new InvalidOperationException("请先认证。");
                    response.Roles = identity.GetRoles();
                    break;
                case "mapped-users":
                    if (identity == null) throw new InvalidOperationException("请先认证。");
                    response.MappedUsers = identity.GetMappedUsers();
                    break;
                case "groups":
                    if (identity == null) throw new InvalidOperationException("请先认证。");
                    response.Groups = identity.GetGroups();
                    break;
                case "authenticate":
                    if (identity != null) throw new InvalidOperationException("已经认证。");
                    identity = authenticate(request.ConnectionString, request.UserName, request.Password, request.Domain);
                    break;
                case "connect":
                    if (identity == null) throw new InvalidOperationException("请先认证。");
                    if (instrument != null) throw new InvalidOperationException("已经连接仪器。");
                    instrument = identity.ConnectInstrument(request.InstrumentId, request.ProjectId,
                        TimeSpan.FromSeconds(request.InitializationTimeoutSeconds));
                    break;
                case "sources":
                    EnsureInstrument();
                    response.Sources = instrument.GetInjectionSources().Select(source => new CdsBridgeSource
                    {
                        Id = source.Id, DeviceId = source.DeviceId, DisplayName = source.DisplayName,
                        SupportsUseMethodVolume = source.SupportsUseMethodVolume
                    }).ToArray();
                    break;
                case "submit":
                    EnsureInstrument();
                    response.RunId = instrument.Submit(new CdsSingleRunRequest
                    {
                        SampleName = request.SampleName, SampleLocation = request.SampleLocation,
                        AcquisitionMethod = request.AcquisitionMethod, ResultPath = request.ResultPath,
                        ResultFilename = request.ResultFilename, Description = request.Description,
                        CustomColumnName = request.CustomColumnName, CustomColumnValue = request.CustomColumnValue,
                        AdditionalCustomParameters = request.AdditionalCustomParameters,
                        InjectionVolumeUl = request.InjectionVolumeUl,
                        InjectionSource = new InjectionSource { Id = request.SourceId, DeviceId = request.DeviceId }
                    });
                    break;
                case "validate-location":
                    EnsureInstrument();
                    response.LocationValid = instrument.ValidateLocation(request.SourceId, request.DeviceId, request.SampleLocation);
                    break;
                case "validate-volume":
                    EnsureInstrument();
                    if (!request.InjectionVolumeUl.HasValue) throw new ArgumentException("显式进样量为必填。");
                    response.VolumeValid = instrument.ValidateVolume(request.SourceId, request.DeviceId, request.SampleLocation,
                        request.AcquisitionMethod, request.InjectionVolumeUl.Value);
                    break;
                case "method-status":
                    EnsureInstrument();
                    var methodStatus = instrument.GetMethodStatus(request.AcquisitionMethod);
                    response.MethodCanLoad = methodStatus.CanLoadMethod;
                    response.MethodCanSave = methodStatus.CanSaveMethod;
                    break;
                case "status":
                    EnsureInstrument();
                    var status = instrument.GetStatus();
                    response.InstrumentState = status.InstrumentState;
                    response.LastRunId = status.LastRunId;
                    response.LastRunStatus = status.LastRunStatus;
                    response.LastRunChangeUtc = status.LastRunChangeUtc;
                    response.LastRunSampleName = status.LastRunSampleName;
                    response.LastRunLocation = status.LastRunLocation;
                    response.LastRunResultFilePath = status.LastRunResultFilePath;
                    response.LastRunCreatedResultPaths = status.LastRunCreatedResultPaths;
                    response.RecentRunEvents = status.RecentRunEvents;
                    response.LastQueueStatus = status.LastQueueStatus;
                    response.LastQueueStatusUtc = status.LastQueueStatusUtc;
                    response.LastQueueChangeAction = status.LastQueueChangeAction;
                    response.LastQueueChangeCount = status.LastQueueChangeCount;
                    response.LastQueueChangeUtc = status.LastQueueChangeUtc;
                    break;
                case "abort-current":
                    EnsureInstrument();
                    var outcome = instrument.AbortCurrentRun();
                    response.AbortResultCode = outcome.Code;
                    response.AbortHasErrors = outcome.HasErrors;
                    response.RunId = outcome.RunId;
                    break;
                case "close":
                    Dispose();
                    break;
                default:
                    throw new ArgumentException("未知的原生桥接命令。");
            }
            return response;
        }

        private void EnsureInstrument()
        {
            if (instrument == null) throw new InvalidOperationException("请先连接仪器。");
        }

        public void Dispose()
        {
            if (identity != null)
            {
                var previous = identity;
                identity = null;
                instrument = null;
                previous.Dispose();
            }
        }
    }

    internal static class HostProgram
    {
        [STAThread]
        public static void Main()
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            using (var engine = new CdsBridgeEngine())
                Run(Console.In, Console.Out, engine);
        }

        internal static void Run(TextReader input, TextWriter output, CdsBridgeEngine engine)
        {
            var inputJson = new JavaScriptSerializer { MaxJsonLength = 65536 };
            var outputJson = new JavaScriptSerializer { MaxJsonLength = 1048576 };
            string line;
            while ((line = input.ReadLine()) != null)
            {
                CdsBridgeRequest request = null;
                try
                {
                    request = inputJson.Deserialize<CdsBridgeRequest>(line);
                    var response = engine.Handle(request);
                    output.WriteLine(outputJson.Serialize(response));
                    output.Flush();
                    if (request.Command == "close") return;
                }
                catch (Exception failure)
                {
                    var message = "原生操作失败（" + failure.GetType().Name + "）。";
                    var submissionFailure = failure as CdsSubmissionException;
                    try { engine.Dispose(); }
                    catch (Exception cleanup) { message += " 会话关闭失败（" + cleanup.GetType().Name + "）。"; }
                    output.WriteLine(outputJson.Serialize(new CdsBridgeResponse
                    {
                        RequestId = request == null ? null : request.RequestId,
                        Ok = false,
                        Error = message,
                        RunId = submissionFailure == null || submissionFailure.RunId == Guid.Empty
                            ? (Guid?)null : submissionFailure.RunId
                    }));
                    output.Flush();
                    return;
                }
            }
        }
    }
}
