using WalkUpReplica.Core;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("Supply the absolute path to the fake native bridge.");
var directory = Path.Combine(Path.GetTempPath(), $"walkup-bridge-{Guid.NewGuid():N}");
var path = Path.Combine(directory, "queue.json");
try
{
    VerifyContract();
    await VerifyAsync("success");
    await VerifyAsync("exit");
    await VerifyAsync("error");
    await VerifyStopAsync("accepted");
    await VerifyStopAsync("rejected");
    await VerifyStopAsync("errors");
    await VerifyStopAsync("lost");
    Console.WriteLine("Cross-process bridge and queue tests passed using a fake controller.");
}
finally
{
    if (File.Exists(path)) File.Delete(path);
    if (File.Exists(path + ".lock")) File.Delete(path + ".lock");
    if (Directory.Exists(directory)) Directory.Delete(directory);
}

void VerifyContract()
{
    using var file = File.OpenRead(args[0]);
    using var pe = new PEReader(file);
    var metadata = pe.GetMetadataReader();
    foreach (var type in new[] { typeof(CdsBridgeRequest), typeof(CdsBridgeResponse), typeof(CdsBridgeSource), typeof(CdsCustomParameter), typeof(CdsBridgeRole), typeof(CdsBridgePrincipal), typeof(CdsBridgeRunEvent) })
    {
        var native = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Single(t => metadata.GetString(t.Name) == type.Name && metadata.GetString(t.Namespace) == "WalkUpReplica.Core");
        var nativeNames = native.GetProperties().Select(h => metadata.GetString(metadata.GetPropertyDefinition(h).Name)).Order().ToArray();
        var managedNames = type.GetProperties().Select(p => p.Name).Order().ToArray();
        if (!nativeNames.SequenceEqual(managedNames)) throw new Exception($"Bridge contract mismatch: {type.Name}.");
    }
}

async Task VerifyAsync(string scenario)
{
    Environment.SetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_SUBMIT", scenario == "exit" ? "1" : null);
    Environment.SetEnvironmentVariable("WALKUP_FAKE_REJECT_SUBMIT", scenario == "error" ? "1" : null);
    try
    {
        await using var bridge = CdsBridgeClient.Start(args[0]);
        await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "authenticate", ConnectionString = "connection", UserName = "user", Password = "test-password"
        });
        var permissions = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "root-permissions" });
        if (permissions.RootPermissionKeys is not ["Root.Read", "Root.Configure"])
            throw new Exception("Cross-runtime root permission mapping failed.");
        var roles = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "roles" });
        if (roles.Roles is not [{ Id: 7, Name: "Reader", PermissionKeys: ["Root.Read"] }])
            throw new Exception("Cross-runtime role mapping failed.");
        var users = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "mapped-users" });
        if (users.MappedUsers is not [{ Id: 1, Name: "User", Domain: "Domain", Kind: "MappedUser" }])
            throw new Exception("Cross-runtime mapped-user mapping failed.");
        var groups = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "groups" });
        if (groups.Groups is not [{ Id: 2, Name: "Internal", Kind: "InternalGroup" },
                                  { Id: 3, Name: "Mapped", Domain: "Domain", Kind: "MappedGroup" }])
            throw new Exception("Cross-runtime group mapping failed.");
        await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "connect", InstrumentId = "instrument", ProjectId = "project", InitializationTimeoutSeconds = 1
        });
        var sources = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "sources" });
        if (sources.Sources is not [{ Id: "injector", DeviceId: "device" }])
            throw new Exception("Cross-runtime injection-source mapping failed.");
        var goodLocation = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "validate-location", SourceId = "injector", DeviceId = "device", SampleLocation = "A1"
        });
        var badLocation = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "validate-location", SourceId = "injector", DeviceId = "device", SampleLocation = "BAD"
        });
        if (goodLocation.LocationValid != true || badLocation.LocationValid != false || badLocation.Error is not null)
            throw new Exception("Cross-runtime location validation or diagnostic handling failed.");
        var goodVolume = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "validate-volume", SourceId = "injector", DeviceId = "device", SampleLocation = "A1",
            AcquisitionMethod = "method", InjectionVolumeUl = 5
        });
        var badVolume = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "validate-volume", SourceId = "injector", DeviceId = "device", SampleLocation = "A1",
            AcquisitionMethod = "method", InjectionVolumeUl = 20
        });
        if (goodVolume.VolumeValid != true || badVolume.VolumeValid != false || badVolume.Error is not null)
            throw new Exception("Cross-runtime volume validation or diagnostic handling failed.");
        var methodStatus = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "method-status", AcquisitionMethod = "method"
        });
        var missingMethod = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "method-status", AcquisitionMethod = "missing"
        });
        if (methodStatus.MethodCanLoad != true || methodStatus.MethodCanSave != false ||
            missingMethod.MethodCanLoad != false || missingMethod.MethodCanSave != false || missingMethod.Error is not null)
            throw new Exception("Cross-runtime method status or diagnostic handling failed.");
        var queue = new SampleQueue(new QueueStore(path));
        var sample = new SampleRequest(scenario == "exit" ? "断线样品" : scenario == "error" ? "错误样品" : "样品",
            "operator", "A1", "method", "results", 5, "", SamplePriority.Normal,
            new WorkflowValue("Routine", "Batch", true, "批次甲", "other", "批次甲\n批次乙",
                ImmutableArray.Create(new WorkflowColumnValue("Project", true, "项目乙", null)), "instrument"));
        var item = queue.Add(sample);
        var details = new CdsDispatchDetails("instrument", "project", "injector", "device", "文件名");
        var dispatcher = new SampleDispatcher(queue, new CdsBridgeAdapter(bridge, details));
        if (scenario != "success")
        {
            try
            {
                await dispatcher.DispatchAsync(item.Id, sample, details, CancellationToken.None);
                throw new Exception("Expected a failed submission.");
            }
            catch (InvalidDataException) when (scenario == "exit") { }
            catch (InvalidOperationException failure) when (scenario == "error")
            {
                if (!failure.Message.Contains("1b492594-10c7-41e2-90d8-23cd344b4dc2") ||
                    failure.Message.Contains("test-password") || failure.Message.Contains("sensitive"))
                    throw new Exception("Submission failure must preserve run ID without exposing diagnostics.");
            }
            var stored = new SampleQueue(new QueueStore(path)).Samples.Single(x => x.Id == item.Id);
            if (stored.Status != DispatchStatus.Unknown || stored.CdsDetails != details)
                throw new Exception("Lost response was not persisted as unknown.");
            if (scenario == "error" && stored.RemoteRunId != new Guid("1b492594-10c7-41e2-90d8-23cd344b4dc2"))
                throw new Exception("The reported run ID was not saved for reconciliation.");
            if (scenario == "exit" && stored.RemoteRunId is not null)
                throw new Exception("A run ID was invented after the response was lost.");
            try
            {
                await dispatcher.DispatchAsync(item.Id, sample, details, CancellationToken.None);
                throw new Exception("Unexpected retry.");
            }
            catch (InvalidOperationException) { }
            if (scenario == "error")
            {
                queue.RecordReview(item.Id, ReviewOutcome.RecordFound, "reviewer", "checked");
                var reviewed = new SampleQueue(new QueueStore(path)).Samples.Single(x => x.Id == item.Id);
                if (reviewed.Status != DispatchStatus.Reviewed || reviewed.RemoteRunId != stored.RemoteRunId)
                    throw new Exception("Review lost the reported run ID.");
            }
        }
        else
        {
            await dispatcher.DispatchAsync(item.Id, sample, details, CancellationToken.None);
            var status = CdsStatusSnapshot.FromResponse(await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "status" }));
            if (status.InstrumentState != "Run" || status.LastRunId != new Guid("1b492594-10c7-41e2-90d8-23cd344b4dc2") ||
                status.LastRunStatus != "Acquiring" || status.LastRunChangeUtc is null ||
                status.LastRunSampleName != "样品" || status.LastRunLocation != "A1" ||
                status.LastRunResultFilePath != @"C:\Results\sample.d" ||
                status.LastRunCreatedResultPaths is not [@"C:\Results\one.d", @"C:\Results\two.d"] ||
                status.RecentRunEvents is not [{ Status: "Acquiring", DetailsObserved: true, SampleName: "样品",
                    Location: "A1", ResultFilePath: @"C:\Results\sample.d" }] ||
                status.LastQueueStatus != "Paused" || status.LastQueueStatusUtc is null ||
                status.LastQueueChangeAction != "Add" || status.LastQueueChangeCount != 1 || status.LastQueueChangeUtc is null)
                throw new Exception("Cross-process live status mapping failed.");
            var stored = new SampleQueue(new QueueStore(path)).Samples.Single(x => x.Id == item.Id);
            if (stored.Status != DispatchStatus.Accepted ||
                stored.RemoteRunId != new Guid("1b492594-10c7-41e2-90d8-23cd344b4dc2") ||
                stored.CdsDetails != details)
                throw new Exception("Cross-process submission receipt was not persisted.");
            var observed = status.FindEventForSample(stored, "instrument", "project");
            if (observed?.RunId != stored.RemoteRunId || observed.Status != "Acquiring" ||
                status.FindEventForSample(stored, "other", "project") is not null)
                throw new Exception("Cross-process run event association failed.");
        }

    }
    finally
    {
        Environment.SetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_SUBMIT", null);
        Environment.SetEnvironmentVariable("WALKUP_FAKE_REJECT_SUBMIT", null);
    }
}

async Task VerifyStopAsync(string scenario)
{
    var before = File.ReadAllBytes(path);
    Environment.SetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_ABORT", scenario == "lost" ? "1" : null);
    Environment.SetEnvironmentVariable("WALKUP_FAKE_ABORT_ERRORS", scenario == "errors" ? "1" : null);
    Environment.SetEnvironmentVariable("WALKUP_FAKE_REJECT_ABORT", scenario == "rejected" ? "1" : null);
    try
    {
        await using var bridge = CdsBridgeClient.Start(args[0]);
        await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "authenticate", Password = "test-password" });
        await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "connect", InstrumentId = "instrument", ProjectId = "project", InitializationTimeoutSeconds = 1
        });
        var initial = CdsStatusSnapshot.FromResponse(await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "status" }));
        if (initial.InstrumentState != "Idle" || initial.LastRunId is not null ||
            initial.LastQueueStatus is not null || initial.LastQueueChangeAction is not null ||
            initial.RecentRunEvents is not { Count: 0 })
            throw new Exception("Initial state must not invent a run event.");
        if (scenario == "lost")
        {
            try
            {
                await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "abort-current" });
                throw new Exception("Expected lost stop response.");
            }
            catch (InvalidDataException) { }
            try
            {
                await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "abort-current" });
                throw new Exception("Unexpected stop retry.");
            }
            catch (InvalidOperationException) { }
        }
        else
        {
            var response = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "abort-current" });
            var result = CdsAbortReceipt.FromResponse(response);
            if (result.Accepted != (scenario == "accepted") ||
                result.ResultCode != (scenario == "rejected" ? "MissingPermission" : "OK") ||
                result.HasErrors != (scenario == "errors"))
                throw new Exception("Abort acceptance, rejection or errors were misreported.");
            if (response.Error is not null && response.Error.Contains("sensitive"))
                throw new Exception("Abort diagnostic details must not leak.");
        }
        if (!before.SequenceEqual(File.ReadAllBytes(path)))
            throw new Exception("A stop response must not change local submission state.");
    }
    finally
    {
        Environment.SetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_ABORT", null);
        Environment.SetEnvironmentVariable("WALKUP_FAKE_ABORT_ERRORS", null);
        Environment.SetEnvironmentVariable("WALKUP_FAKE_REJECT_ABORT", null);
    }
}
