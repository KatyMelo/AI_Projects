using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Agilent.OpenLAB.Acquisition.AutomationCore;
using Agilent.OpenLAB.Acquisition.AutomationInstrument;
using WalkUpReplica.NativeCds;
using WalkUpReplica.Core;

internal static class Program
{
    private static void Main()
    {
        var source = new InjectionSource { SupportsUseMethodVolume = true };
        var sample = new CdsSingleRunRequest
        {
            SampleName = "sample",
            SampleLocation = "A1",
            AcquisitionMethod = "method",
            ResultPath = "results",
            ResultFilename = "sample",
            UserTicket = "test-ticket",
            InjectionSource = source
        };
        var parameters = CdsSingleRunSubmitter.CreateParameters(sample);
        Check(parameters.UseMethodInjectionVolume && parameters.SampleName == "sample" &&
            parameters.SampleLocation == "A1" && parameters.InjectionsPerSample == 1 &&
            parameters.ResultPath == "results" && parameters.ResultFilename == "sample" &&
            object.ReferenceEquals(source, parameters.SelectedInjection), "method-volume mapping");
        sample.InjectionVolumeUl = 5;
        parameters = CdsSingleRunSubmitter.CreateParameters(sample);
        Check(!parameters.UseMethodInjectionVolume && parameters.InjectionVolume == 5, "explicit volume mapping");
        sample.CustomColumnName = "Batch";
        sample.CustomColumnValue = "B1";
        sample.AdditionalCustomParameters = new[] { new CdsCustomParameter { Name = "Project", Value = "P1" } };
        parameters = CdsSingleRunSubmitter.CreateParameters(sample);
        Check((string)parameters.SampleCustomParameters["Batch"] == "B1" &&
            (string)parameters.SampleCustomParameters["Project"] == "P1", "multiple custom text parameter mapping");
        sample.AdditionalCustomParameters[0].Name = "Batch";
        Throws<ArgumentException>(() => CdsSingleRunSubmitter.CreateParameters(sample));
        sample.AdditionalCustomParameters = null;
        sample.CustomColumnValue = null;
        Throws<ArgumentException>(() => CdsSingleRunSubmitter.CreateParameters(sample));
        sample.CustomColumnName = null;
        sample.InjectionVolumeUl = double.NaN;
        Throws<ArgumentException>(() => CdsSingleRunSubmitter.CreateParameters(sample));
        sample.InjectionVolumeUl = null;
        source.SupportsUseMethodVolume = false;
        Throws<ArgumentException>(() => CdsSingleRunSubmitter.CreateParameters(sample));
        source.SupportsUseMethodVolume = true;

        var id = Guid.NewGuid();
        var submitter = new CdsSingleRunSubmitter(_ => new RunSubmissionResult(id));
        Check(submitter.Submit(sample) == id, "returned run ID");
        Throws<InvalidOperationException>(() => new CdsSingleRunSubmitter(_ => null).Submit(sample));
        Throws<InvalidOperationException>(() => new CdsSingleRunSubmitter(_ => new RunSubmissionResult(Guid.Empty)).Submit(sample));
        Throws<InvalidOperationException>(() => new CdsSingleRunSubmitter(_ => new RunSubmissionResult(id, new[] { "error" })).Submit(sample));
        Throws<InvalidOperationException>(() => new CdsSingleRunSubmitter(_ => new RunSubmissionResult(id, new[] { " " })).Submit(sample));
        try
        {
            new CdsSingleRunSubmitter(_ => new RunSubmissionResult(id, new[] { "failed test-ticket" })).Submit(sample);
            throw new Exception("Expected a submission error.");
        }
        catch (InvalidOperationException ex)
        {
            Check(!ex.Message.Contains("test-ticket"), "ticket redaction");
        }
        var calls = 0;
        sample.InjectionVolumeUl = 0;
        Throws<ArgumentException>(() => new CdsSingleRunSubmitter(_ =>
        {
            calls++;
            return new RunSubmissionResult(id);
        }).Submit(sample));
        Check(calls == 0, "invalid request must not reach CDS");
        TestSession();
        TestIdentity();
        TestBridge();
        TestStatusAndAbort();
        Console.WriteLine("Native CDS single-run mapping and response checks passed without an instrument connection.");
    }

    private static void TestSession()
    {
        var fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            Check(session.ValidateLocation("injector", "device", "A1"), "valid sample location");
            Check(!session.ValidateLocation("injector", "device", "BAD"), "invalid sample location");
            Throws<InvalidOperationException>(() => session.ValidateLocation("other", "device", "A1"));
            Throws<ArgumentException>(() => session.ValidateLocation("injector", "device", " "));
            Check(fake.LocationChecks == 2 && fake.Submissions == 0, "location checks use selected source and do not submit");
            Check(session.ValidateVolume("injector", "device", "A1", "method", 5), "valid explicit volume");
            Check(!session.ValidateVolume("injector", "device", "A1", "method", 20), "invalid explicit volume");
            Throws<ArgumentException>(() => session.ValidateVolume("injector", "device", "A1", "method", double.NaN));
            Throws<ArgumentException>(() => session.ValidateVolume("injector", "device", "A1", "method", 0));
            Throws<InvalidOperationException>(() => session.ValidateVolume("other", "device", "A1", "method", 5));
            Check(fake.VolumeChecks == 2 && fake.Submissions == 0, "volume checks use current source and do not submit");
            var status = session.GetMethodStatus("method");
            Check(status.CanLoadMethod && !status.CanSaveMethod, "method status flags");
            Throws<ArgumentException>(() => session.GetMethodStatus(" "));
            fake.NullMethodStatus = true;
            Throws<InvalidOperationException>(() => session.GetMethodStatus("method"));
            fake.NullMethodStatus = false;
            Check(fake.MethodChecks == 2 && fake.Submissions == 0, "method status does not submit samples");
            var sample = new CdsSingleRunRequest
            {
                SampleName = "sample", SampleLocation = "A1", AcquisitionMethod = "method",
                ResultPath = "results", ResultFilename = "sample", UserTicket = "ticket",
                InjectionSource = new InjectionSource { Id = "injector", DeviceId = "device" },
                InjectionVolumeUl = 5
            };
            fake.VolumeValid = false;
            Throws<InvalidOperationException>(() => session.Submit(sample));
            Check(fake.Submissions == 0, "rejected volume must not submit");
            fake.VolumeValid = true;
            Check(session.Submit(sample) == fake.RunId && fake.Submissions == 1, "session submission");
            sample.UserTicket = "other";
            Throws<ArgumentException>(() => session.Submit(sample));
            sample.UserTicket = "ticket";
            sample.InjectionSource.Id = "unknown";
            Throws<InvalidOperationException>(() => session.Submit(sample));
            fake.RaiseDisconnect();
            Throws<InvalidOperationException>(() => session.Submit(sample));
        }
        Check(fake.Disposed, "session disposal");

        fake = new FakeControl { DisconnectDuringLocationCheck = true };
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            Throws<InvalidOperationException>(() => session.ValidateLocation("injector", "device", "A1"));
            Check(fake.LocationChecks == 1, "disconnection invalidates location result");
        }

        fake = new FakeControl { ControlResult = TakeControlReturnCode.SomeoneElseHasControl };
        using (var session = new CdsInstrumentSession(fake))
            Throws<InvalidOperationException>(() => session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromSeconds(1)));
        Check(fake.Disposed && fake.Disconnects == 1 && fake.Submissions == 0, "failed ownership cleanup");

        fake = new FakeControl { FireInitialized = false };
        using (var session = new CdsInstrumentSession(fake))
            Throws<TimeoutException>(() => session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromMilliseconds(20)));
        Check(fake.Disposed && fake.Disconnects == 1, "initialization timeout cleanup");

        fake = new FakeControl { NullInitializationData = true };
        using (var session = new CdsInstrumentSession(fake))
            Throws<TimeoutException>(() => session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromMilliseconds(20)));
        Check(fake.ControlChecks == 0 && fake.Disposed && fake.Disconnects == 1,
            "missing initialization data cannot request instrument control");

        fake = new FakeControl { NullInitializationEvent = true };
        using (var session = new CdsInstrumentSession(fake))
            Throws<TimeoutException>(() => session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromMilliseconds(20)));
        Check(fake.ControlChecks == 0, "missing initialization event cannot request instrument control");

        fake = new FakeControl { NullInitializationData = true, ThenValidInitialization = true };
        using (var session = new CdsInstrumentSession(fake))
            session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromSeconds(1));
        Check(fake.ControlChecks == 1, "later initialization with data permits control check");

        fake = new FakeControl { ControlResult = TakeControlReturnCode.SomeoneElseHasControl, FailDisconnect = true };
        try
        {
            using (var session = new CdsInstrumentSession(fake))
                session.ConnectAndTakeControl("connection", "ticket", "i", "p", TimeSpan.FromSeconds(1));
            throw new Exception("Expected ownership and cleanup errors.");
        }
        catch (AggregateException ex)
        {
            Check(ex.InnerExceptions.Count == 2 && fake.Disposed, "ownership and cleanup errors remain visible");
        }
    }

    private static void TestIdentity()
    {
        var fakeIdentity = new FakeIdentity();
        var fakeControl = new FakeControl();
        using (var identity = new CdsIdentitySession(fakeIdentity, () => fakeControl))
        {
            Check(identity.GetRootPermissionKeys().Length == 2, "root permissions are read without instrument control");
            Check(identity.GetRoles().Length == 1 && identity.GetRoles()[0].PermissionKeys[0] == "Root.Read",
                "roles are read without instrument control");
            Check(identity.GetMappedUsers().Length == 1 && identity.GetGroups().Length == 2,
                "mapped users and groups are read without instrument control");
            var instrument = identity.ConnectInstrument("instrument", "project", TimeSpan.FromSeconds(1));
            var sample = new CdsSingleRunRequest
            {
                SampleName = "sample", SampleLocation = "A1", AcquisitionMethod = "method",
                ResultPath = "results", ResultFilename = "sample",
                InjectionSource = new InjectionSource { Id = "injector", DeviceId = "device" },
                InjectionVolumeUl = 5
            };
            Check(instrument.Submit(sample) == fakeControl.RunId, "session supplies the authenticated ticket");
        }
        Check(fakeIdentity.Disposed && fakeControl.Disposed && fakeControl.Disconnects == 1, "identity cleanup");
        fakeIdentity = new FakeIdentity { Expired = true };
        Throws<InvalidOperationException>(() => new CdsIdentitySession(fakeIdentity, () => new FakeControl()));
        fakeIdentity = new FakeIdentity();
        var creations = 0;
        using (var identity = new CdsIdentitySession(fakeIdentity, () =>
        {
            creations++;
            return new FakeControl();
        }))
        {
            fakeIdentity.Expired = true;
            Throws<InvalidOperationException>(() => identity.ConnectInstrument("instrument", "project", TimeSpan.FromSeconds(1)));
            Throws<InvalidOperationException>(() => identity.GetRootPermissionKeys());
            Throws<InvalidOperationException>(() => identity.GetRoles());
            Throws<InvalidOperationException>(() => identity.GetMappedUsers());
            Throws<InvalidOperationException>(() => identity.GetGroups());
            Check(creations == 0, "expired identity cannot create an instrument controller");
        }
        fakeIdentity = new FakeIdentity { RootPermissions = null };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetRootPermissionKeys());
        fakeIdentity = new FakeIdentity { Users = new CdsBridgePrincipal[0], Groups = new CdsBridgePrincipal[0] };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Check(identity.GetMappedUsers().Length == 0 && identity.GetGroups().Length == 0, "empty lists remain valid");
        fakeIdentity = new FakeIdentity { Users = null };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetMappedUsers());
        fakeIdentity = new FakeIdentity { Users = Enumerable.Repeat(
            new CdsBridgePrincipal { Id = 1, Name = "user", Kind = "MappedUser" }, 101).ToArray() };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetMappedUsers());
        fakeIdentity = new FakeIdentity { Groups = new[] {
            new CdsBridgePrincipal { Id = 1, Name = new string('x', 257), Kind = "InternalGroup" } } };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetGroups());
        fakeIdentity = new FakeIdentity { Groups = Enumerable.Repeat(
            new CdsBridgePrincipal { Id = 1, Name = "group", Kind = "InternalGroup" }, 101).ToArray() };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetGroups());
        fakeIdentity = new FakeIdentity { Roles = new[] { new CdsBridgeRole { Name = "role", PermissionKeys = null } } };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetRoles());
        fakeIdentity = new FakeIdentity { Roles = new[] { new CdsBridgeRole { Name = "role", PermissionKeys = new string[0] } } };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetRoles());
        fakeIdentity = new FakeIdentity { RootPermissions = new string[0] };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Check(identity.GetRootPermissionKeys().Length == 0, "empty permission list is not an error");
        fakeIdentity = new FakeIdentity { RootPermissions = new[] { "  " } };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetRootPermissionKeys());
        fakeIdentity = new FakeIdentity { RootPermissions = new[] { new string('x', 1025) } };
        using (var identity = new CdsIdentitySession(fakeIdentity, () => new FakeControl()))
            Throws<InvalidOperationException>(() => identity.GetRootPermissionKeys());
    }

        private static void TestBridge()
        {
            var fakeIdentity = new FakeIdentity();
            var fakeControl = new FakeControl();
            var json = new JavaScriptSerializer();
            using (var unauthenticated = new CdsBridgeEngine((c, u, p, d) => new CdsIdentitySession(fakeIdentity, () => fakeControl)))
            {
                Throws<InvalidOperationException>(() => unauthenticated.Handle(new CdsBridgeRequest { RequestId = "0", Command = "root-permissions" }));
                Throws<InvalidOperationException>(() => unauthenticated.Handle(new CdsBridgeRequest { RequestId = "0", Command = "roles" }));
                Throws<InvalidOperationException>(() => unauthenticated.Handle(new CdsBridgeRequest { RequestId = "0", Command = "mapped-users" }));
                Throws<InvalidOperationException>(() => unauthenticated.Handle(new CdsBridgeRequest { RequestId = "0", Command = "groups" }));
            }
            var requests = new[]
            {
                new CdsBridgeRequest { RequestId = "1", Command = "authenticate", Password = "secret" },
                new CdsBridgeRequest { RequestId = "2", Command = "connect", InstrumentId = "i", ProjectId = "p", InitializationTimeoutSeconds = 1 },
                new CdsBridgeRequest { RequestId = "3", Command = "sources" },
                new CdsBridgeRequest { RequestId = "4", Command = "submit", SampleName = "样品", SampleLocation = "A1",
                    AcquisitionMethod = "method", ResultPath = "results", ResultFilename = "result",
                    CustomColumnName = "Batch", CustomColumnValue = "B1",
                    AdditionalCustomParameters = new[] { new CdsCustomParameter { Name = "Project", Value = "P1" } },
                    SourceId = "injector", DeviceId = "device", InjectionVolumeUl = 5 },
                new CdsBridgeRequest { RequestId = "5", Command = "close" }
            };
            var text = string.Join("\n", Array.ConvertAll(requests, json.Serialize));
            var output = new StringWriter();
            using (var engine = new CdsBridgeEngine((c, u, p, d) => new CdsIdentitySession(fakeIdentity, () => fakeControl)))
                HostProgram.Run(new StringReader(text), output, engine);
            var lines = output.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            Check(lines.Length == requests.Length, "one bridge response per request");
            var responses = Array.ConvertAll(lines, json.Deserialize<CdsBridgeResponse>);
            for (var i = 0; i < requests.Length; i++)
                Check(responses[i].Ok && responses[i].RequestId == requests[i].RequestId, "bridge response correlation");
            Check(responses[2].Sources.Length == 1 && responses[2].Sources[0].Id == "injector", "bridge injection sources");
            Check(responses[3].RunId == fakeControl.RunId && fakeControl.Submissions == 1, "bridge submission and run ID");
            Check(fakeControl.CustomValue == "B1", "bridge custom parameter propagation");
            Check(fakeControl.SecondCustomValue == "P1", "bridge additional parameter propagation");
            Check(fakeIdentity.Disposed && fakeControl.Disposed, "bridge close cleanup");

            output = new StringWriter();
            using (var engine = new CdsBridgeEngine((c, u, p, d) => { throw new InvalidOperationException("secret ticket"); }))
                HostProgram.Run(new StringReader(json.Serialize(requests[0])), output, engine);
            Check(!output.ToString().Contains("secret") && !output.ToString().Contains("ticket"),
                "bridge errors never expose native exception messages");
            var error = json.Deserialize<CdsBridgeResponse>(output.ToString());
            Check(!error.Ok && error.RequestId == "1" && error.Error.Contains("InvalidOperationException"), "bridge failure response");

            var largeControl = new FakeControl();
            using (var engine = new CdsBridgeEngine((c, u, p, d) => new CdsIdentitySession(new FakeIdentity(), () => largeControl)))
            {
                engine.Handle(new CdsBridgeRequest { RequestId = "1", Command = "authenticate", Password = "secret" });
                engine.Handle(new CdsBridgeRequest { RequestId = "2", Command = "connect", InstrumentId = "i", ProjectId = "p", InitializationTimeoutSeconds = 1 });
                var path = new string('\u0001', 4096);
                for (var i = 0; i < 20; i++)
                    largeControl.RaiseRunChange(Guid.NewGuid(), RunRecordStatus.Acquiring,
                        new string('\u0001', 256), new string('\u0001', 256), path);
                output = new StringWriter();
                HostProgram.Run(new StringReader(json.Serialize(new CdsBridgeRequest { RequestId = "3", Command = "status" })), output, engine);
                var largeJson = output.ToString();
                Check(largeJson.Length > 65536 && largeJson.Length < 1048576, "bounded large event history response");
                var large = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Deserialize<CdsBridgeResponse>(largeJson);
                Check(large.Ok && large.RecentRunEvents.Length == 20 &&
                    large.RecentRunEvents[0].ResultFilePath == path, "large event history is not truncated");
            }
        }
    private static void TestStatusAndAbort()
    {
        var fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            Throws<InvalidOperationException>(() => session.GetStatus());
            Throws<InvalidOperationException>(() => session.AbortCurrentRun());
            Check(fake.Aborts == 0, "disconnected session must not abort");
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            Check(session.GetStatus().LastQueueStatus == null, "queue state is unknown without an event");
            Check(session.GetStatus().LastQueueChangeAction == null, "queue change is unknown without an event");
            Check(session.GetStatus().RecentRunEvents.Length == 0, "new session has no run event history");
            fake.State = InstrumentState.Run;
            fake.RaiseRunChange(fake.RunId, RunRecordStatus.Acquiring, "样品", "A1", @"C:\Results\sample.d",
                new[] { @"C:\Results\one.d", @"C:\Results\two.d" });
            fake.RaiseQueueStatus(RunQueueStatusEnum.Paused);
            fake.RaiseQueueChange();
            var status = session.GetStatus();
            Check(status.InstrumentState == "Run" && status.LastRunId == fake.RunId &&
                status.LastRunStatus == "Acquiring" && !string.IsNullOrEmpty(status.LastRunChangeUtc) &&
                status.LastQueueStatus == "Paused" && !string.IsNullOrEmpty(status.LastQueueStatusUtc) &&
                status.LastQueueChangeAction == "Add" && status.LastQueueChangeCount == 1 &&
                !string.IsNullOrEmpty(status.LastQueueChangeUtc) && status.RecentRunEvents.Length == 1 &&
                status.RecentRunEvents[0].RunId == fake.RunId && status.LastRunSampleName == "样品" &&
                status.LastRunLocation == "A1" && status.LastRunResultFilePath == @"C:\Results\sample.d" &&
                status.LastRunCreatedResultPaths.Length == 2 &&
                status.LastRunCreatedResultPaths[1] == @"C:\Results\two.d", "status snapshot");
            fake.RaiseRunChange(fake.RunId, RunRecordStatus.Acquiring);
            var later = session.GetStatus();
            Check(later.LastRunSampleName == null && later.LastRunLocation == null && later.LastRunResultFilePath == null &&
                later.LastRunCreatedResultPaths == null && later.RecentRunEvents[0].DetailsObserved == true &&
                later.RecentRunEvents[0].SampleName == "样品" &&
                later.RecentRunEvents[0].CreatedResultPaths[1] == @"C:\Results\two.d" &&
                later.RecentRunEvents[1].DetailsObserved == true && later.RecentRunEvents[1].SampleName == null,
                "missing event details do not reuse an older event");
            fake.AbortCode = AbortRunResultCode.MissingPermission;
            var abort = session.AbortCurrentRun();
            Check(abort.Code == "MissingPermission" && abort.RunId == fake.RunId && !abort.HasErrors && fake.Aborts == 1,
                "rejected abort remains distinguishable");
            fake.AbortCode = AbortRunResultCode.OK;
            fake.AbortWithErrors = true;
            Check(session.AbortCurrentRun().HasErrors, "abort errors are surfaced");
            fake.ReturnNullAbort = true;
            Throws<InvalidOperationException>(() => session.AbortCurrentRun());
            fake.RaiseDisconnect();
            Throws<InvalidOperationException>(() => session.GetStatus());
            Throws<InvalidOperationException>(() => session.AbortCurrentRun());
            Check(fake.Aborts == 3, "disconnect must prevent another abort");
        }
        fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            var ids = new Guid[21];
            for (var i = 0; i < ids.Length; i++)
            {
                ids[i] = Guid.NewGuid();
                fake.RaiseRunChange(ids[i], RunRecordStatus.Acquiring);
            }
            var events = session.GetStatus().RecentRunEvents;
            Check(events.Length == 20 && events[0].RunId == ids[1] && events[19].RunId == ids[20],
                "run event history is bounded and keeps reception order");
        }
        fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            fake.RaiseRunChange(Guid.Empty, RunRecordStatus.Acquiring);
            Throws<InvalidOperationException>(() => session.GetStatus());
        }
        fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            fake.RaiseRunChange(fake.RunId, RunRecordStatus.Acquiring, null, null, new string('x', 4097));
            Throws<InvalidOperationException>(() => session.GetStatus());
        }
        fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            fake.RaiseRunChange(fake.RunId, RunRecordStatus.Acquiring, null, null, "path", new string[21]);
            Throws<InvalidOperationException>(() => session.GetStatus());
        }
        fake = new FakeControl();
        using (var session = new CdsInstrumentSession(fake))
        {
            session.ConnectAndTakeControl("connection", "ticket", "instrument", "project", TimeSpan.FromSeconds(1));
            fake.RaiseQueueChangeWithoutRecords();
            var status = session.GetStatus();
            Check(status.LastQueueChangeAction == "Add" && status.LastQueueChangeCount == null &&
                !string.IsNullOrEmpty(status.LastQueueChangeUtc), "queue event with unspecified record count");
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Failed: " + name);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal sealed class FakeControl : ICdsInstrumentControl
    {
        public event EventHandler<AppIntializedEventArgs> Initialized;
        public event EventHandler Disconnected;
        public event EventHandler<RunRecordChangedEventArgs> RunRecordChanged;
        public event EventHandler<RunQueueStatusChangedEventArgs> RunQueueStatusChanged;
        public event EventHandler<RunRecordCollectionChangedEventArgs> RunRecordCollectionChanged;
        public bool IsConnected { get; private set; }
        public InstrumentState State = InstrumentState.Idle;
        public InstrumentState CurrentInstrumentState { get { return State; } }
        public bool FireInitialized = true;
        public bool NullInitializationEvent;
        public bool NullInitializationData;
        public bool ThenValidInitialization;
        public bool VolumeValid = true;
        public bool DisconnectDuringLocationCheck;
        public bool NullMethodStatus;
        public bool FailDisconnect;
        public bool ExitOnSubmit;
        public bool RejectSubmit;
        public bool CheckBridgeParameters;
        public string CustomValue;
        public string SecondCustomValue;
        public bool Disposed;
        public int Disconnects;
        public int Submissions;
        public int ControlChecks;
        public int LocationChecks;
        public int VolumeChecks;
        public int MethodChecks;
        public int Aborts;
        public bool ReturnNullAbort;
        public bool ExitOnAbort;
        public bool AbortWithErrors;
        public AbortRunResultCode AbortCode = AbortRunResultCode.OK;
        public Guid RunId = Guid.NewGuid();
        public TakeControlReturnCode ControlResult = TakeControlReturnCode.OK;
        public IEnumerable<InjectionSource> InjectionSources
        {
            get { return new[] { new InjectionSource { Id = "injector", DeviceId = "device", SupportsUseMethodVolume = true } }; }
        }
        public bool EstablishConnection(string connectionString, string userTicket, string instrumentId, string projectId)
        {
            IsConnected = true;
            if (FireInitialized && Initialized != null)
            {
                Initialized(this, NullInitializationEvent ? null : new AppIntializedEventArgs
                    { Data = NullInitializationData ? null : new InjectionSource[0] });
                if (ThenValidInitialization)
                    Initialized(this, new AppIntializedEventArgs { Data = new InjectionSource[0] });
            }
            return true;
        }
        public bool CanTakeInstrumentControl() { ControlChecks++; return true; }
        public TakeControlReturnCode TakeInstrumentControl() { return ControlResult; }
        public bool ValidateSampleLocation(InjectionSource source, string location, out string error)
        {
            Check(source.Id == "injector" && source.DeviceId == "device", "current source used for location validation");
            LocationChecks++;
            if (DisconnectDuringLocationCheck) RaiseDisconnect();
            error = location == "A1" ? null : "sensitive location validation detail";
            return location == "A1";
        }
        public bool ValidateInjectionVolume(InjectionSource source, double volume, string location, string method, out string error)
        {
            Check(source.Id == "injector" && source.DeviceId == "device" && location == "A1" && method == "method",
                "current source, location and method used for volume validation");
            VolumeChecks++;
            var valid = VolumeValid && volume <= 10;
            error = valid ? null : "sensitive volume validation detail";
            return valid;
        }
        public MethodStatusResult CheckAcquisitionMethodStatus(string method)
        {
            MethodChecks++;
            return NullMethodStatus ? null : new MethodStatusResult(method == "method", "sensitive load reason",
                false, "sensitive save reason");
        }
        public RunSubmissionResult SubmitSingleRun(SingleRunParams parameters)
        {
            Submissions++;
            if (parameters.SampleCustomParameters != null && parameters.SampleCustomParameters.ContainsKey("Batch"))
                CustomValue = (string)parameters.SampleCustomParameters["Batch"];
            if (parameters.SampleCustomParameters != null && parameters.SampleCustomParameters.ContainsKey("Project"))
                SecondCustomValue = (string)parameters.SampleCustomParameters["Project"];
            if (CheckBridgeParameters)
                Check((parameters.SampleName == "样品" || parameters.SampleName == "断线样品" || parameters.SampleName == "错误样品")
                    && parameters.SampleLocation == "A1" && parameters.AcquisitionMethod == "method"
                    && parameters.ResultPath == "results" && parameters.ResultFilename == "文件名"
                    && parameters.UserTicket == "ticket" && parameters.InjectionVolume == 5
                    && parameters.SelectedInjection.Id == "injector" && CustomValue == "批次甲"
                    && SecondCustomValue == "项目乙", "cross-process parameter mapping");
            if (ExitOnSubmit) Environment.Exit(0);
            if (RejectSubmit) return new RunSubmissionResult(RunId, new[] { "sensitive test-password" });
            State = InstrumentState.Run;
            RaiseRunChange(RunId, RunRecordStatus.Acquiring, parameters.SampleName, parameters.SampleLocation,
                @"C:\Results\sample.d", new[] { @"C:\Results\one.d", @"C:\Results\two.d" });
            RaiseQueueStatus(RunQueueStatusEnum.Paused);
            RaiseQueueChange();
            return new RunSubmissionResult(RunId);
        }
        public AbortRunResult AbortCurrentSingleOrSequenceRun()
        {
            Aborts++;
            if (ExitOnAbort) Environment.Exit(0);
            if (ReturnNullAbort) return null;
            if (AbortWithErrors) return new AbortRunResult(AbortCode, RunId, new[] { "sensitive stop detail" });
            if (AbortCode == AbortRunResultCode.OK) RaiseRunChange(RunId, RunRecordStatus.Aborting);
            return new AbortRunResult(AbortCode, RunId);
        }
        public void RaiseRunChange(Guid id, RunRecordStatus status, string name = null, string location = null,
            string resultPath = null, string[] resultPaths = null)
        {
            var handler = RunRecordChanged;
            if (handler != null) handler(this, new RunRecordChangedEventArgs(new RunRecordUpdate
                { Id = id, Status = status, SampleName = name, Location = location, ResultFilePath = resultPath,
                    CreatedResultPaths = resultPaths }));
        }
        public void RaiseQueueStatus(RunQueueStatusEnum status)
        {
            var handler = RunQueueStatusChanged;
            if (handler != null) handler(this, new RunQueueStatusChangedEventArgs(status));
        }
        public void RaiseQueueChange()
        {
            var handler = RunRecordCollectionChanged;
            if (handler != null)
                handler(this, new RunRecordCollectionChangedEventArgs(ChangeAction.Add,
                    new List<IRunRecord> { new RunRecord() }, null, null));
        }
        public void RaiseQueueChangeWithoutRecords()
        {
            var handler = RunRecordCollectionChanged;
            if (handler != null) handler(this, new RunRecordCollectionChangedEventArgs(ChangeAction.Add, null, null, null));
        }
        public void Disconnect()
        {
            Disconnects++;
            if (FailDisconnect) throw new InvalidOperationException("disconnect failed");
            RaiseDisconnect();
        }
        public void RaiseDisconnect()
        {
            IsConnected = false;
            if (Disconnected != null) Disconnected(this, EventArgs.Empty);
        }
        public void Dispose() { Disposed = true; }
    }

    internal sealed class FakeIdentity : ICdsIdentity
    {
        public bool Expired;
        public bool Disposed;
        public string[] RootPermissions = new[] { "Root.Read", "Root.Configure" };
        public CdsBridgeRole[] Roles = new[] { new CdsBridgeRole { Id = 7, Name = "Reader", PermissionKeys = new[] { "Root.Read" } } };
        public CdsBridgePrincipal[] Users = new[] { new CdsBridgePrincipal { Id = 1, Name = "User", Domain = "Domain", Kind = "MappedUser" } };
        public CdsBridgePrincipal[] Groups = new[] {
            new CdsBridgePrincipal { Id = 2, Name = "Internal", Kind = "InternalGroup" },
            new CdsBridgePrincipal { Id = 3, Name = "Mapped", Domain = "Domain", Kind = "MappedGroup" } };
        public string ConnectionString { get { return "connection"; } }
        public string Ticket { get { return "ticket"; } }
        public bool IsExpired { get { return Expired; } }
        public string[] GetRootPermissionKeys() { return RootPermissions; }
        public CdsBridgeRole[] GetRoles() { return Roles; }
        public CdsBridgePrincipal[] GetMappedUsers() { return Users; }
        public CdsBridgePrincipal[] GetGroups() { return Groups; }
        public void Dispose() { Disposed = true; }
    }
}

internal static class FakeHostProgram
{
    [STAThread]
    public static void Main()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        var control = new Program.FakeControl
        {
            RunId = new Guid("1b492594-10c7-41e2-90d8-23cd344b4dc2"),
            ExitOnSubmit = Environment.GetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_SUBMIT") == "1",
            RejectSubmit = Environment.GetEnvironmentVariable("WALKUP_FAKE_REJECT_SUBMIT") == "1",
            ExitOnAbort = Environment.GetEnvironmentVariable("WALKUP_FAKE_EXIT_ON_ABORT") == "1",
            AbortWithErrors = Environment.GetEnvironmentVariable("WALKUP_FAKE_ABORT_ERRORS") == "1",
            AbortCode = Environment.GetEnvironmentVariable("WALKUP_FAKE_REJECT_ABORT") == "1"
                ? AbortRunResultCode.MissingPermission : AbortRunResultCode.OK,
            CheckBridgeParameters = true
        };
        using (var engine = new CdsBridgeEngine((c, u, p, d) =>
            new CdsIdentitySession(new Program.FakeIdentity(), () => control)))
            HostProgram.Run(Console.In, Console.Out, engine);
    }
}
