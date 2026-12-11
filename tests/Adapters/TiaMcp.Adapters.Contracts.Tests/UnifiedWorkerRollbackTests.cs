extern alias unifiedworkerfixture;
using TiaMcp.Adapters.Contracts;
using Xunit;
using Worker = unifiedworkerfixture::TiaMcp.Adapters.PlcFoundationEngine;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class UnifiedWorkerRollbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Completed_reply_without_rollback_returns_normally(bool changed)
    {
        var worker = new Worker { NativeMayHaveChanged = changed, NativeReply = new HmiMessage {
            Message = "completed", Meta = new Dictionary<string, object?> { ["operationSuccess"] = true } } };
        var reply = worker.Hmi.ExecuteUnifiedHmi(Request(), false);
        Assert.Same(worker.NativeReply, reply.Value);
        Assert.Null(reply.Failure);
        Assert.Equal(1, worker.NativeCalls);
        Assert.Equal(changed, reply.MayHaveChanged);
        Assert.False(reply.OutcomeUnknown);
    }

    [Theory]
    [InlineData("partial", false)]
    [InlineData("unknown", true)]
    public void Rollback_reply_retains_its_reset_policy(string outcome, bool reset)
    {
        var worker = new Worker { NativeMayHaveChanged = true, NativeReply = new HmiMessage {
            Meta = new Dictionary<string, object?> { ["operationSuccess"] = false, ["rollbackOutcome"] = outcome } } };
        var reply = worker.Hmi.ExecuteUnifiedHmi(Request(), false);
        Assert.Same(worker.NativeReply, reply.Value);
        Assert.Null(reply.Failure);
        Assert.Equal(1, worker.NativeCalls);
        Assert.True(reply.MayHaveChanged);
        Assert.Equal(reset, reply.OutcomeUnknown);
    }

    [Theory]
    [InlineData("restored", true, false)]
    [InlineData("partial", false, true)]
    [InlineData("unknown", false, true)]
    public void Classic_worker_retains_only_unsettled_write_outcomes(string outcome, bool restored, bool unknown)
    {
        var worker = new Worker { NativeMayHaveChanged = true, NativeReply = new HmiMessage {
            Meta = new Dictionary<string, object?> { ["operationSuccess"] = false,
                ["rollbackCompleted"] = restored, ["rollbackOutcome"] = outcome } } };
        var reply = worker.Hmi.ExecuteHmi(new HmiRequest { Operation = "ManageClassicHmiFolder", DryRun = false }, false);
        Assert.Same(worker.NativeReply, reply.Value);
        Assert.Null(reply.Failure);
        Assert.Equal(1, worker.NativeCalls);
        Assert.Equal(!restored, reply.MayHaveChanged);
        Assert.Equal(unknown, reply.OutcomeUnknown);
        Assert.Equal(unknown, worker.NativeReply.Meta.ContainsKey("writeOutcomeUnknown"));
    }

    // ARCH-4C-3: the HMI facade swaps the ambient HMI statics around the native call and restores the previous values in its finally
    // block, also when a non-recoverable failure propagates (classic) or a failure becomes the reply (Unified). Kept in this class so
    // no other test of this fixture swaps the statics in parallel.
    [Fact]
    public void Classic_worker_restores_the_ambient_hmi_values_when_a_nonrecoverable_failure_propagates()
    {
        var failure = new unifiedworkerfixture::Siemens.Engineering.NonRecoverableException();
        var worker = new Worker { LookupFailure = failure };
        var before = Seed();
        Assert.Same(failure, Assert.Throws<unifiedworkerfixture::Siemens.Engineering.NonRecoverableException>(
            () => worker.Hmi.ExecuteHmi(new HmiRequest { Operation = "ManageClassicHmiFolder", DryRun = false }, false)));
        Assert.Equal(5, worker.AmbientInCall.Length);
        // Swapped during the call: renderer, export failure and trace writer; the Unified inputs and content token are untouched.
        Assert.NotSame(before[0], worker.AmbientInCall[0]);
        Assert.NotSame(before[1], worker.AmbientInCall[1]);
        Assert.NotSame(before[2], worker.AmbientInCall[2]);
        Assert.Same(before[3], worker.AmbientInCall[3]);
        Assert.Same(before[4], worker.AmbientInCall[4]);
        Assert.Equal(before, Worker.Ambient());
    }

    [Fact]
    public void Unified_worker_restores_the_ambient_hmi_values_after_a_failed_call()
    {
        var worker = new Worker { LookupFailure = new InvalidOperationException("lookup failed") };
        var before = Seed();
        var reply = worker.Hmi.ExecuteUnifiedHmi(Request(), false);
        Assert.Equal("lookup failed", reply.Failure!.Message);
        Assert.Equal(5, worker.AmbientInCall.Length);
        Assert.All(Enumerable.Range(0, before.Length), i => Assert.NotSame(before[i], worker.AmbientInCall[i]));
        Assert.Equal("fixture-token", ((Func<string, Dictionary<string, object?>, string>)worker.AmbientInCall[4]!)("scope", new()));
        Assert.Equal(before, Worker.Ambient());
    }

    // ExecuteUnified (HmiOperations.Unified.cs) swaps eight statics, including UnifiedCodecs.Current (the facade itself while the call runs),
    // and restores every one of them in its finally block after a failed call.
    [Fact]
    public void Unified_model_worker_restores_all_eight_ambient_values_after_a_failed_call()
    {
        var worker = new Worker { LookupFailure = new InvalidOperationException("lookup failed") };
        var hmi = Seed();
        var requestInputs = new Dictionary<string, object?>();
        var codecs = new PreviousCodecs();
        Worker.SetUnifiedAmbient(requestInputs, 7, codecs);
        var before = Worker.UnifiedAmbient();
        Assert.Equal(new object?[] { requestInputs, 7, hmi[0], codecs, hmi[3], hmi[4], hmi[2], hmi[1] }, before);
        var request = new UnifiedRequest { Operation = "GetUnifiedObjectProperties", SoftwarePath = "HMI", DryRun = true,
            Inputs = new Dictionary<string, UnifiedValue>(StringComparer.Ordinal) { ["x"] = new UnifiedValue { Kind = "string", Text = "v" } } };
        var reply = worker.Hmi.ExecuteUnified(request, true);
        Assert.Equal(nameof(InvalidOperationException), reply.Failure!.Code);
        var during = worker.UnifiedAmbientInCall;
        Assert.Equal(8, during.Length);
        Assert.All(Enumerable.Range(0, before.Length), i => Assert.NotEqual(before[i], during[i]));
        Assert.Same(worker.Hmi, during[3]);
        Assert.Equal(21, during[1]);
        Assert.Equal("v", ((Dictionary<string, object?>)during[0]!)["x"]);
        Assert.Equal(before, Worker.UnifiedAmbient());
        Assert.Same(codecs, Worker.UnifiedAmbient()[3]);
    }

    // ARCH-TAIL-1a: a throw while ExecuteUnified sets the statics (an input whose properties are missing fails in HmiInput, the fifth
    // assignment) or creates the Unified session (after all eight) propagates unchanged, and the finally block still restores all eight.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unified_model_worker_restores_all_eight_ambient_values_when_setup_throws(bool inputFails)
    {
        var failure = new InvalidOperationException("session failed");
        var worker = new Worker { SessionFailure = inputFails ? null : failure };
        Seed();
        Worker.SetUnifiedAmbient(new Dictionary<string, object?>(), 7, new PreviousCodecs());
        var before = Worker.UnifiedAmbient();
        var input = new UnifiedValue { Kind = "string", Text = "v" };
        if (inputFails) input.Properties = null!;
        var request = new UnifiedRequest { Operation = "GetUnifiedObjectProperties", SoftwarePath = "HMI", DryRun = true,
            Inputs = new Dictionary<string, UnifiedValue>(StringComparer.Ordinal) { ["x"] = input } };
        if (inputFails) Assert.Throws<ArgumentNullException>(() => worker.Hmi.ExecuteUnified(request, true));
        else Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => worker.Hmi.ExecuteUnified(request, true)));
        Assert.Equal(0, worker.NativeCalls);
        Assert.Equal(before, Worker.UnifiedAmbient());
    }

    private sealed class PreviousCodecs : IUnifiedCodecs
    {
        public Func<string, string, Dictionary<string, object?>>? AnalyzeUnifiedScript { get; set; }
        public Func<string, string, UnifiedScriptPair>? ReadUnifiedScriptPair { get; set; }
        public Func<string, string, string, UnifiedScriptPair>? ComposeUnifiedScriptPair { get; set; }
        public Action<string, string>? RequireUnifiedPlainFile { get; set; }
        public Action<string>? ValidateUnifiedScript { get; set; }
        public Func<string, string, string, IEnumerable<Dictionary<string, object?>>>? DecodeUnifiedDocument { get; set; }
    }

    private static object?[] Seed()
    {
        Func<Dictionary<string, object?>, string> renderer = _ => "previous";
        Action<Exception> exportFailure = _ => { };
        Action<string, string> traceWriter = (_, _) => { };
        var inputs = new Dictionary<string, UnifiedHmiInput>();
        Func<string, Dictionary<string, object?>, string> token = (_, _) => "previous";
        Worker.SetAmbient(renderer, exportFailure, traceWriter, inputs, token);
        return new object?[] { renderer, exportFailure, traceWriter, inputs, token };
    }

    private static UnifiedHmiRequest Request() => new() {
        Operation = "EnsureUnifiedHmiScreen", HmiSoftwarePath = "HMI", ScreenName = "Main", DryRun = false };
}
