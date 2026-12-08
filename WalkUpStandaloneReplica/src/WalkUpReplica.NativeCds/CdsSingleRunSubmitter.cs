using System;
using System.Linq;
using System.Collections.Generic;
using Agilent.OpenLAB.Acquisition.AutomationCore;
using Agilent.OpenLAB.Acquisition.AutomationInstrument;
using WalkUpReplica.Core;

namespace WalkUpReplica.NativeCds
{
    public sealed class CdsSingleRunRequest
    {
        public string SampleName { get; set; }
        public string SampleLocation { get; set; }
        public string AcquisitionMethod { get; set; }
        public string ResultPath { get; set; }
        public string ResultFilename { get; set; }
        public string Description { get; set; }
        public string CustomColumnName { get; set; }
        public string CustomColumnValue { get; set; }
        public CdsCustomParameter[] AdditionalCustomParameters { get; set; }
        public double? InjectionVolumeUl { get; set; }
        public string UserTicket { get; set; }
        public InjectionSource InjectionSource { get; set; }
    }

    internal sealed class CdsSubmissionException : InvalidOperationException
    {
        public Guid RunId { get; private set; }
        public CdsSubmissionException(string message, Guid runId) : base(message) { RunId = runId; }
    }

    public sealed class CdsSingleRunSubmitter
    {
        private readonly Func<SingleRunParams, RunSubmissionResult> submit;

        public CdsSingleRunSubmitter(IInstrumentController controller)
        {
            if (controller == null) throw new ArgumentNullException("controller");
            submit = controller.SubmitSingleRun;
        }

        internal CdsSingleRunSubmitter(Func<SingleRunParams, RunSubmissionResult> submit)
        {
            if (submit == null) throw new ArgumentNullException("submit");
            this.submit = submit;
        }

        public Guid Submit(CdsSingleRunRequest request)
        {
            var parameters = CreateParameters(request);
            var result = submit(parameters);
            if (result == null)
                throw new InvalidOperationException("CDS 未返回提交结果；必须核对 CDS，不能自动重试。");
            var errors = result.AllErrorMessages;
            if (errors == null)
                throw new InvalidOperationException("CDS 返回结果缺少错误信息集合；必须核对 CDS，不能自动重试。");
            var messages = errors.Select(message => string.IsNullOrWhiteSpace(message)
                ? "(无错误详情)" : message.Replace(request.UserTicket, "[票据已隐藏]")).ToArray();
            if (messages.Length != 0)
                throw new CdsSubmissionException(
                    "CDS 报告提交错误；运行 ID: " + result.RunId + "。必须核对 CDS，不能自动重试。 " + string.Join("; ", messages),
                    result.RunId);
            if (result.RunId == Guid.Empty)
                throw new InvalidOperationException("CDS 未返回有效运行 ID；必须核对 CDS，不能自动重试。");
            return result.RunId;
        }

        public static SingleRunParams CreateParameters(CdsSingleRunRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (string.IsNullOrWhiteSpace(request.SampleName) ||
                string.IsNullOrWhiteSpace(request.SampleLocation) ||
                string.IsNullOrWhiteSpace(request.AcquisitionMethod) ||
                string.IsNullOrWhiteSpace(request.ResultPath) ||
                string.IsNullOrWhiteSpace(request.ResultFilename) ||
                string.IsNullOrWhiteSpace(request.UserTicket) ||
                request.InjectionSource == null)
                throw new ArgumentException("样品、位置、采集方法、结果路径和文件名、用户票据及进样源均为必填。");

            if (request.InjectionVolumeUl.HasValue &&
                (double.IsNaN(request.InjectionVolumeUl.Value) || double.IsInfinity(request.InjectionVolumeUl.Value) ||
                 request.InjectionVolumeUl.Value <= 0))
                throw new ArgumentException("进样量必须是大于 0 的有限数字。");
            if (!request.InjectionVolumeUl.HasValue && !request.InjectionSource.SupportsUseMethodVolume)
                throw new ArgumentException("所选进样源不支持使用方法中的进样量。");
            if ((request.CustomColumnName == null) != (request.CustomColumnValue == null) ||
                (request.CustomColumnName != null && (string.IsNullOrWhiteSpace(request.CustomColumnName) ||
                    string.IsNullOrWhiteSpace(request.CustomColumnValue))))
                throw new ArgumentException("自定义列名称和值必须同时填写。");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (request.CustomColumnName != null) names.Add(request.CustomColumnName);
            if (request.AdditionalCustomParameters != null)
            {
                if (request.AdditionalCustomParameters.Length > 49)
                    throw new ArgumentException("自定义参数过多。");
                foreach (var column in request.AdditionalCustomParameters)
                    if (column == null || string.IsNullOrWhiteSpace(column.Name) ||
                        string.IsNullOrWhiteSpace(column.Value) || !names.Add(column.Name))
                        throw new ArgumentException("附加自定义列名称和值无效或重复。");
            }

            var parameters = new SingleRunParams
            {
                SampleName = request.SampleName,
                SampleLocation = request.SampleLocation,
                AcquisitionMethod = request.AcquisitionMethod,
                ResultPath = request.ResultPath,
                ResultFilename = request.ResultFilename,
                SampleDescription = request.Description ?? string.Empty,
                SelectedInjection = request.InjectionSource,
                UserTicket = request.UserTicket,
                InjectionsPerSample = 1,
                UseMethodInjectionVolume = !request.InjectionVolumeUl.HasValue
            };
            if (request.InjectionVolumeUl.HasValue)
                parameters.InjectionVolume = request.InjectionVolumeUl.Value;
            if (names.Count != 0)
            {
                parameters.SampleCustomParameters = new CustomParameters();
                if (request.CustomColumnName != null)
                    parameters.SampleCustomParameters[request.CustomColumnName] = request.CustomColumnValue;
                if (request.AdditionalCustomParameters != null)
                    foreach (var column in request.AdditionalCustomParameters)
                        parameters.SampleCustomParameters[column.Name] = column.Value;
            }
            return parameters;
        }
    }
}
