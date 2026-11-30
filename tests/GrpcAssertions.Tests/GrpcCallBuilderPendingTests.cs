using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using GrpcAssertions;

namespace GrpcAssertions.Tests;

/// <summary>
/// Tests for the pending unary calls of <see cref="GrpcCallBuilder"/>: <c>SuccessAfter</c> and <c>UntilCanceled</c>.
/// The expected behavior in each state (waiting, answered, failed, canceled by the caller's token, disposed) is what a
/// real <c>Grpc.Net.Client</c> call against a Kestrel server over HTTP/2 reports, recorded when the builders were made.
/// </summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class GrpcCallBuilderPendingTests
{
    private const string StatusNotComplete = "Unable to get the status because the call is not complete.";
    private const string TrailersNotAvailable = "Can't get the call trailers because the call has not completed successfully.";
    private const string CanceledByClient = "Call canceled by the client.";
    private const string Disposed = "gRPC call disposed.";

    [Test]
    public async Task SuccessAfter_WhileTheGateIsOpen_WaitsAsARealCallDoes(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        await AssertWaitingAsync(call);
    }

    [Test]
    public async Task SuccessAfter_GateCompletes_AnswersWithTheResponseOkAndEmptyMetadata(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        gate.SetResult();

        await Assert.That(await call.ResponseAsync).IsEqualTo("reply");
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.OK);
        await Assert.That(call.GetStatus().Detail).IsEqualTo(string.Empty);
        await Assert.That(call.GetTrailers().Count).IsEqualTo(0);
        await Assert.That(call.GetTrailers()).IsSameReferenceAs(call.GetTrailers());
        await Assert.That((await call.ResponseHeadersAsync).Count).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessAfter_AlreadyCompletedGate_AnswersBeforeItReturns(CancellationToken ct)
    {
        using var call = GrpcCallBuilder.SuccessAfter(Task.CompletedTask, "reply", ct);

        await Assert.That(call.ResponseAsync.IsCompletedSuccessfully).IsTrue();
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.OK);
    }

    [Test]
    public async Task SuccessAfter_GateFaultsWithRpcException_FailsWithItsStatusAndTrailers(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        var trailers = new Metadata { { "error-code", "E7" } };
        var exception = new RpcException(new Status(StatusCode.Unavailable, "server down"), trailers);
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        gate.SetException(exception);

        var thrown = await Assert.That(async () => await call.ResponseAsync).Throws<RpcException>();
        await Assert.That(thrown).IsSameReferenceAs(exception);
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.Unavailable);
        await Assert.That(call.GetStatus().Detail).IsEqualTo("server down");
        await Assert.That(call.GetTrailers()).IsSameReferenceAs(trailers);
        await Assert.That((await call.ResponseHeadersAsync).Count).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessAfter_GateFaultsWithAnotherException_FailsAsFaultedDoes(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        var exception = new TimeoutException("too slow");
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        gate.SetException(exception);

        var thrown = await Assert.That(async () => await call.ResponseAsync).Throws<TimeoutException>();
        await Assert.That(thrown).IsSameReferenceAs(exception);
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.Unknown);
        await Assert.That(call.GetStatus().Detail).IsEqualTo("too slow");
        await Assert.That(call.GetTrailers().Count).IsEqualTo(0);
        await Assert.That(call.GetTrailers()).IsSameReferenceAs(call.GetTrailers());
        await Assert.That((await call.ResponseHeadersAsync).Count).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessAfter_GateFaultsWithSeveralExceptions_FailsWithTheFirst(CancellationToken ct)
    {
        var first = new InvalidOperationException("first");
        var gate = Task.WhenAll(Task.FromException(first), Task.FromException(new TimeoutException("second")));
        using var call = GrpcCallBuilder.SuccessAfter(gate, "reply", ct);

        var thrown = await Assert.That(async () => await call.ResponseAsync).Throws<InvalidOperationException>();
        await Assert.That(thrown).IsSameReferenceAs(first);
    }

    [Test]
    public async Task SuccessAfter_GateCanceled_FailsWithTaskCanceledExceptionAndCancelled(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        gate.SetCanceled(ct);

        await Assert.That(async () => await call.ResponseAsync).Throws<TaskCanceledException>();
        await Assert.That(call.ResponseAsync.IsFaulted).IsTrue();
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.Cancelled);
        await Assert.That(call.GetTrailers().Count).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessAfter_TokenCanceledWhileWaiting_EndsAsCanceledByTheClient(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new TaskCompletionSource();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", caller.Token);

        await caller.CancelAsync();

        await AssertEndedByClientAsync(call, CanceledByClient);
        await Assert.That(call.GetStatus().DebugException).IsTypeOf<OperationCanceledException>();
    }

    [Test]
    public async Task SuccessAfter_GateCompletesAfterTheTokenEndedTheCall_ChangesNothing(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new TaskCompletionSource();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", caller.Token);

        await caller.CancelAsync();
        gate.SetResult();

        await AssertEndedByClientAsync(call, CanceledByClient);
    }

    [Test]
    public async Task SuccessAfter_GateFaultsAfterTheTokenEndedTheCall_ChangesNothing(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new TaskCompletionSource();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", caller.Token);

        await caller.CancelAsync();
        gate.SetException(new RpcException(new Status(StatusCode.Internal, "late")));

        await AssertEndedByClientAsync(call, CanceledByClient);
    }

    [Test]
    public async Task SuccessAfter_AlreadyCanceledToken_EndsAtOnce(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new TaskCompletionSource();
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", caller.Token);

        await Assert.That(call.ResponseAsync.IsFaulted).IsTrue();
        await AssertEndedByClientAsync(call, CanceledByClient);
    }

    [Test]
    public async Task SuccessAfter_AlreadyCanceledTokenAndCompletedGate_EndsByTheToken(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        using var call = GrpcCallBuilder.SuccessAfter(Task.CompletedTask, "reply", caller.Token);

        await AssertEndedByClientAsync(call, CanceledByClient);
    }

    [Test]
    public async Task SuccessAfter_TokenCanceledAfterTheAnswer_ChangesNothing(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.SuccessAfter(Task.CompletedTask, "reply", caller.Token);

        await caller.CancelAsync();

        await Assert.That(await call.ResponseAsync).IsEqualTo("reply");
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.OK);
        await Assert.That(call.GetTrailers().Count).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessAfter_DisposedWhileWaiting_EndsAsDisposed(CancellationToken ct)
    {
        var gate = new TaskCompletionSource();
        var call = GrpcCallBuilder.SuccessAfter(gate.Task, "reply", ct);

        call.Dispose();
        gate.SetResult();

        await AssertEndedByClientAsync(call, Disposed);
        await Assert.That(call.GetStatus().DebugException).IsNull();
    }

    [Test]
    public async Task SuccessAfter_DisposedAfterTheAnswer_ChangesNothing(CancellationToken ct)
    {
        var call = GrpcCallBuilder.SuccessAfter(Task.CompletedTask, "reply", ct);

        call.Dispose();

        await Assert.That(await call.ResponseAsync).IsEqualTo("reply");
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.OK);
    }

    [Test]
    public async Task SuccessAfter_NullGate_ThrowsArgumentNull(CancellationToken ct)
    {
        await Assert.That(() => GrpcCallBuilder.SuccessAfter<string>(null!, "reply", ct)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task SuccessAfter_NullResponse_ThrowsArgumentNull(CancellationToken ct)
    {
        await Assert.That(() => GrpcCallBuilder.SuccessAfter<string>(Task.CompletedTask, null!, ct)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task SuccessAfter_TokenThatCannotBeCanceled_AnswersWhenTheGateCompletes(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gate = new TaskCompletionSource();
        using var call = GrpcCallBuilder.SuccessAfter(gate.Task, 42, CancellationToken.None);

        await Assert.That(call.ResponseAsync.IsCompleted).IsFalse();
        gate.SetResult();

        await Assert.That(await call.ResponseAsync).IsEqualTo(42);
    }

    [Test]
    public async Task UntilCanceled_WhileTheTokenRuns_WaitsAsARealCallDoes(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.UntilCanceled<string>(caller.Token);

        await AssertWaitingAsync(call);
    }

    [Test]
    public async Task UntilCanceled_TokenCanceled_EndsAsCanceledByTheClient(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.UntilCanceled<string>(caller.Token);

        await caller.CancelAsync();

        await AssertEndedByClientAsync(call, CanceledByClient);
        await Assert.That(call.GetStatus().DebugException).IsTypeOf<OperationCanceledException>();
    }

    [Test]
    public async Task UntilCanceled_AlreadyCanceledToken_EndsAtOnce(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        using var call = GrpcCallBuilder.UntilCanceled<string>(caller.Token);

        await Assert.That(call.ResponseAsync.IsFaulted).IsTrue();
        await AssertEndedByClientAsync(call, CanceledByClient);
    }

    [Test]
    public async Task UntilCanceled_TokenThatCannotBeCanceled_WaitsUntilDisposed(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = GrpcCallBuilder.UntilCanceled<string>(CancellationToken.None);

        await AssertWaitingAsync(call);
        call.Dispose();

        await AssertEndedByClientAsync(call, Disposed);
    }

    [Test]
    public async Task UntilCanceled_DisposedThenCanceled_KeepsTheFirstEnd(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        var call = GrpcCallBuilder.UntilCanceled<string>(caller.Token);

        call.Dispose();
        await caller.CancelAsync();
        call.Dispose();

        await AssertEndedByClientAsync(call, Disposed);
    }

    [Test]
    public async Task UntilCanceled_StatusIsReadableOnceTheResponseFails(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var caller = new CancellationTokenSource();
        using var call = GrpcCallBuilder.UntilCanceled<string>(caller.Token);
        var statusSeenByTheCaller = ObserveStatusAfterTheResponseAsync(call.ResponseAsync, call.GetStatus);

        await caller.CancelAsync();

        await Assert.That((await statusSeenByTheCaller).StatusCode).IsEqualTo(StatusCode.Cancelled);
    }

    /// <summary>Asserts the state of a call that has not ended: no status, no trailers, no headers, no response.</summary>
    private static async Task AssertWaitingAsync(AsyncUnaryCall<string> call)
    {
        var status = await Assert.That(() => call.GetStatus()).Throws<InvalidOperationException>();
        await Assert.That(status!.Message).IsEqualTo(StatusNotComplete);
        var trailers = await Assert.That(() => call.GetTrailers()).Throws<InvalidOperationException>();
        await Assert.That(trailers!.Message).IsEqualTo(TrailersNotAvailable);
        await Assert.That(call.ResponseHeadersAsync.IsCompleted).IsFalse();
        await Assert.That(call.ResponseAsync.IsCompleted).IsFalse();
    }

    /// <summary>Asserts the state of a call the client ended with <see cref="StatusCode.Cancelled"/> and
    /// <paramref name="detail"/>: both tasks fail with one <see cref="RpcException"/>, and the trailers stay unavailable.</summary>
    private static async Task AssertEndedByClientAsync(AsyncUnaryCall<string> call, string detail)
    {
        var response = await Assert.That(async () => await call.ResponseAsync).Throws<RpcException>();
        await Assert.That(response!.StatusCode).IsEqualTo(StatusCode.Cancelled);
        await Assert.That(response.Status.Detail).IsEqualTo(detail);
        await Assert.That(response.Trailers.Count).IsEqualTo(0);
        var headers = await Assert.That(async () => await call.ResponseHeadersAsync).Throws<RpcException>();
        await Assert.That(headers).IsSameReferenceAs(response);
        await Assert.That(call.GetStatus().StatusCode).IsEqualTo(StatusCode.Cancelled);
        await Assert.That(call.GetStatus().Detail).IsEqualTo(detail);
        var trailers = await Assert.That(() => call.GetTrailers()).Throws<InvalidOperationException>();
        await Assert.That(trailers!.Message).IsEqualTo(TrailersNotAvailable);
    }

    /// <summary>Awaits a call's response as a caller does, and reads the status at once when it fails.</summary>
    private static async Task<Status> ObserveStatusAfterTheResponseAsync(Task<string> response, Func<Status> getStatus)
    {
        try
        {
            _ = await response;
            return new Status(StatusCode.OK, "unexpected answer");
        }
        catch (RpcException)
        {
            return getStatus();
        }
    }
}
