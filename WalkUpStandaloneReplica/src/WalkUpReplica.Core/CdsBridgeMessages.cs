using System;

namespace WalkUpReplica.Core
{
    public sealed class CdsBridgeRequest
    {
        public string? RequestId { get; set; }
        public string? Command { get; set; }
        public string? ConnectionString { get; set; }
        public string? UserName { get; set; }
        public string? Password { get; set; }
        public string? Domain { get; set; }
        public string? InstrumentId { get; set; }
        public string? ProjectId { get; set; }
        public int InitializationTimeoutSeconds { get; set; }
        public string? SourceId { get; set; }
        public string? DeviceId { get; set; }
        public string? SampleName { get; set; }
        public string? SampleLocation { get; set; }
        public string? AcquisitionMethod { get; set; }
        public string? ResultPath { get; set; }
        public string? ResultFilename { get; set; }
        public string? Description { get; set; }
        public string? CustomColumnName { get; set; }
        public string? CustomColumnValue { get; set; }
        public CdsCustomParameter[]? AdditionalCustomParameters { get; set; }
        public double? InjectionVolumeUl { get; set; }
    }

    public sealed class CdsCustomParameter
    {
        public string? Name { get; set; }
        public string? Value { get; set; }
    }

    public sealed class CdsBridgeRole
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public string[]? PermissionKeys { get; set; }
    }

    public sealed class CdsBridgeSource
    {
        public string? Id { get; set; }
        public string? DeviceId { get; set; }
        public string? DisplayName { get; set; }
        public bool SupportsUseMethodVolume { get; set; }
    }

    public sealed class CdsBridgeRunEvent
    {
        public Guid? RunId { get; set; }
        public string? Status { get; set; }
        public string? ReceivedUtc { get; set; }
        public bool? DetailsObserved { get; set; }
        public string? SampleName { get; set; }
        public string? Location { get; set; }
        public string? ResultFilePath { get; set; }
        public string?[]? CreatedResultPaths { get; set; }
    }

    public sealed class CdsBridgePrincipal
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public string? Domain { get; set; }
        public string? Kind { get; set; }
    }

    public sealed class CdsBridgeResponse
    {
        public string? RequestId { get; set; }
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public Guid? RunId { get; set; }
        public CdsBridgeSource[]? Sources { get; set; }
        public string? InstrumentState { get; set; }
        public Guid? LastRunId { get; set; }
        public string? LastRunStatus { get; set; }
        public string? LastRunChangeUtc { get; set; }
        public string? LastRunSampleName { get; set; }
        public string? LastRunLocation { get; set; }
        public string? LastRunResultFilePath { get; set; }
        public string?[]? LastRunCreatedResultPaths { get; set; }
        public CdsBridgeRunEvent[]? RecentRunEvents { get; set; }
        public string? LastQueueStatus { get; set; }
        public string? LastQueueStatusUtc { get; set; }
        public string? LastQueueChangeAction { get; set; }
        public int? LastQueueChangeCount { get; set; }
        public string? LastQueueChangeUtc { get; set; }
        public string? AbortResultCode { get; set; }
        public bool? AbortHasErrors { get; set; }
        public bool? LocationValid { get; set; }
        public bool? VolumeValid { get; set; }
        public bool? MethodCanLoad { get; set; }
        public bool? MethodCanSave { get; set; }
        public bool? SupportsCustomTextParameter { get; set; }
        public bool? SupportsMultipleCustomTextParameters { get; set; }
        public string[]? RootPermissionKeys { get; set; }
        public CdsBridgeRole[]? Roles { get; set; }
        public CdsBridgePrincipal[]? MappedUsers { get; set; }
        public CdsBridgePrincipal[]? Groups { get; set; }
    }
}
