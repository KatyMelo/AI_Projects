using System.Text.Json;
using System.Collections.Immutable;
using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class CdsBridgeClientTests
{
    [Fact]
    public async Task CorrelatesResponseAndSerializesUnicode()
    {
        var writer = new StringWriter();
        var id = Guid.NewGuid();
        var reader = new ReplyReader(writer, request => JsonSerializer.Serialize(new CdsBridgeResponse
        {
            RequestId = request.RequestId, Ok = true, RunId = id
        }));
        await using var bridge = new CdsBridgeClient(reader, writer);
        var response = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "submit", SampleName = "样品" });
        Assert.Equal(id, response.RunId);
        var sent = JsonSerializer.Deserialize<CdsBridgeRequest>(writer.ToString())!;
        Assert.Equal("样品", sent.SampleName);
        Assert.False(string.IsNullOrWhiteSpace(sent.RequestId));
    }

    [Fact]
    public async Task AcceptsExpandedBoundedResponsesButRejectsOversizedOnes()
    {
        var writer = new StringWriter();
        var size = 70000;
        var reader = new ReplyReader(writer, request => JsonSerializer.Serialize(new CdsBridgeResponse
        {
            RequestId = request.RequestId, Ok = true, InstrumentState = new string('x', size)
        }));
        await using var bridge = new CdsBridgeClient(reader, writer);
        Assert.Equal(size, (await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "status" })).InstrumentState!.Length);
        size = 1048576;
        await Assert.ThrowsAsync<InvalidDataException>(() => bridge.ExecuteAsync(new CdsBridgeRequest { Command = "status" }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"RequestId\":\"wrong\",\"Ok\":true}")]
    public async Task InvalidResponsePermanentlyFailsSession(string? reply)
    {
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, _ => reply);
        await using var bridge = new CdsBridgeClient(reader, writer);
        await Assert.ThrowsAnyAsync<Exception>(() => bridge.ExecuteAsync(new CdsBridgeRequest { Command = "submit" }));
        var firstWrite = writer.ToString();
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.ExecuteAsync(new CdsBridgeRequest { Command = "submit" }));
        Assert.Equal(firstWrite, writer.ToString());
    }

    [Fact]
    public async Task CancellationBeforeSendingDoesNotWriteOrPoisonSession()
    {
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, request => JsonSerializer.Serialize(new CdsBridgeResponse
        {
            RequestId = request.RequestId, Ok = true
        }));
        await using var bridge = new CdsBridgeClient(reader, writer);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            bridge.ExecuteAsync(new CdsBridgeRequest { Command = "submit" }, cancellation.Token));
        Assert.Equal("", writer.ToString());
        await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "sources" });
    }

    [Fact]
    public async Task CustomParameterDoesNotSubmitToBridgeWithoutCapability()
    {
        var commands = new List<string?>();
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, request =>
        {
            commands.Add(request.Command);
            return JsonSerializer.Serialize(new CdsBridgeResponse { RequestId = request.RequestId, Ok = true });
        });
        await using var bridge = new CdsBridgeClient(reader, writer);
        var adapter = new CdsBridgeAdapter(bridge, new CdsDispatchDetails("i", "p", "s", null, "f"));
        var sample = new SampleRequest("s", "u", "A1", "m", "r", 1, "", SamplePriority.Normal,
            new WorkflowValue("Routine", "Batch", true, "B1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.SubmitAsync(sample, CancellationToken.None));
        Assert.Equal(new[] { "capabilities" }, commands);
    }

    [Fact]
    public async Task AdapterRejectsWorkflowForAnotherInstrumentBeforeSending()
    {
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, request => JsonSerializer.Serialize(
            new CdsBridgeResponse { RequestId = request.RequestId, Ok = true }));
        await using var bridge = new CdsBridgeClient(reader, writer);
        var adapter = new CdsBridgeAdapter(bridge, new CdsDispatchDetails("wrong", "p", "s", null, "f"));
        var sample = new SampleRequest("s", "u", "A1", "m", "r", 1, "", SamplePriority.Normal,
            new WorkflowValue("Routine", "Batch", true, "B1", "correct"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.SubmitAsync(sample, CancellationToken.None));
        Assert.Equal("", writer.ToString());
    }

    [Fact]
    public async Task AdapterRejectsMethodScopeMismatchBeforeSending()
    {
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, request => JsonSerializer.Serialize(
            new CdsBridgeResponse { RequestId = request.RequestId, Ok = true }));
        await using var bridge = new CdsBridgeClient(reader, writer);
        var adapter = new CdsBridgeAdapter(bridge, new CdsDispatchDetails("wrong", "p", "s", null, "f"));
        var sample = new SampleRequest("s", "u", "A1", "m", "r", 1, "", MethodInstrumentIds: "correct");
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.SubmitAsync(sample, CancellationToken.None));
        Assert.Equal("", writer.ToString());
    }

    [Fact]
    public async Task MultipleParametersAreNotSentToAnOlderBridge()
    {
        var commands = new List<string?>();
        var writer = new StringWriter();
        var reader = new ReplyReader(writer, request =>
        {
            commands.Add(request.Command);
            return JsonSerializer.Serialize(new CdsBridgeResponse
            {
                RequestId = request.RequestId, Ok = true, SupportsCustomTextParameter = true
            });
        });
        await using var bridge = new CdsBridgeClient(reader, writer);
        var adapter = new CdsBridgeAdapter(bridge, new CdsDispatchDetails("i", "p", "s", null, "f"));
        var workflow = new WorkflowValue("w", "Batch", true, "B1", null, null,
            ImmutableArray.Create(new WorkflowColumnValue("Project", true, "P1", null)));
        var sample = new SampleRequest("s", "u", "A1", "m", "r", 1, "", SamplePriority.Normal, workflow);
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.SubmitAsync(sample, CancellationToken.None));
        Assert.Equal(new[] { "capabilities" }, commands);
    }

    private sealed class ReplyReader(StringWriter writer, Func<CdsBridgeRequest, string?> reply) : TextReader
    {
        public override Task<string?> ReadLineAsync()
        {
            var line = writer.ToString().TrimEnd('\r', '\n').Split('\n')[^1];
            var request = JsonSerializer.Deserialize<CdsBridgeRequest>(line)!;
            return Task.FromResult(reply(request));
        }
    }
}
