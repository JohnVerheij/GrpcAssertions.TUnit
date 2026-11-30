using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using GrpcAssertions;
using TUnit.Assertions.Extensions;

namespace GrpcAssertions.TUnit.Tests;

/// <summary>
/// Real-use scenarios for the pending unary calls: a fake client that answers when the test lets it, and one whose server
/// never answers, driven through a client wrapper the way a consumer's suite holds a caller at a call or lets a budget
/// cancel it. The fakes are written the way a consumer writes them, with the builders in place of hand-built calls.
/// </summary>
[Category("Smoke")]
[Timeout(10_000)]
internal sealed class PendingCallRealUseTests
{
    [Test]
    public async Task GatedCall_HoldsTheCallerUntilTheTestReleasesIt(CancellationToken ct)
    {
        var client = new FakePlanClient();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.NextGetPlansWaitsFor = gate.Task;
        var wrapper = new PlanReader(client);

        var reading = wrapper.ReadPlansAsync("cycle-1", ct);
        await Assert.That(client.GetPlansCalledCount).IsEqualTo(1);
        await Assert.That(client.NextGetPlansWaitsFor).IsNull().Because("the call took the gate");
        await Assert.That(reading.IsCompleted).IsFalse().Because("the call waits for its gate");

        gate.SetResult();

        await Assert.That(await reading).IsEqualTo("plans for cycle-1");
        await Assert.That(await wrapper.ReadPlansAsync("cycle-2", ct)).IsEqualTo("plans for cycle-2")
            .Because("only the next call waits for the gate");
    }

    [Test]
    public async Task GatedCall_FailedLaterByTheTest_SurfacesTheServersStatus(CancellationToken ct)
    {
        var client = new FakePlanClient();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.NextGetPlansWaitsFor = gate.Task;
        var wrapper = new PlanReader(client);

        var reading = wrapper.ReadPlansAsync("cycle-1", ct);
        gate.SetException(new RpcException(new Status(StatusCode.Unavailable, "server restarting")));

        await Assert.That(async () => await reading).ThrowsGrpcException(StatusCode.Unavailable).WithDetail("server restarting");
    }

    [Test]
    public async Task GatedCall_CallerCancels_EndsWithCancelled(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var client = new FakePlanClient();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.NextGetPlansWaitsFor = gate.Task;
        var wrapper = new PlanReader(client);
        using var caller = new CancellationTokenSource();

        var reading = wrapper.ReadPlansAsync("cycle-1", caller.Token);
        await caller.CancelAsync();

        await Assert.That(async () => await reading).ThrowsGrpcException(StatusCode.Cancelled).WithDetail("Call canceled by the client.");
    }

    [Test]
    public async Task UnansweredCall_BudgetCancelsIt_CountedAtOnceAndReportedCancelled(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var client = new FakePlanClient { NeverAnswersGetPlans = true };
        var wrapper = new PlanReader(client);
        using var budget = new CancellationTokenSource();

        var reading = wrapper.ReadPlansAsync("cycle-1", budget.Token);
        await Assert.That(client.UnansweredCallCount).IsEqualTo(1);
        await Assert.That(reading.IsCompleted).IsFalse().Because("the server never answers");

        await budget.CancelAsync();

        await Assert.That(client.CanceledCallCount).IsEqualTo(1).Because("the count is made as the token is canceled");
        await Assert.That(async () => await reading).ThrowsGrpcException(StatusCode.Cancelled).WithDetail("Call canceled by the client.");
    }

    [Test]
    public async Task UnansweredCall_DisposedByItsCaller_EndsAsDisposed(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var client = new FakePlanClient { NeverAnswersGetPlans = true };
        using var budget = new CancellationTokenSource();

        var call = client.GetPlansAsync("cycle-1", budget.Token);
        call.Dispose();

        await Assert.That(async () => await call).ThrowsGrpcException(StatusCode.Cancelled).WithDetail("gRPC call disposed.");
        await Assert.That(client.CanceledCallCount).IsEqualTo(0).Because("disposal is not a cancel of the token");
    }

    /// <summary>A client wrapper: the code under test, which awaits the call and returns its answer.</summary>
    private sealed class PlanReader(FakePlanClient client)
    {
        /// <summary>Reads the plans of a cycle.</summary>
        public async Task<string> ReadPlansAsync(string cycle, CancellationToken cancellationToken)
        {
            using var call = client.GetPlansAsync(cycle, cancellationToken);
            return await call.ResponseAsync.ConfigureAwait(false);
        }
    }

    /// <summary>A fake client in the shape a consumer writes: the next call waits for a gate the test sets, or the server
    /// never answers and the call ends when its caller cancels it; both are counted.</summary>
    private sealed class FakePlanClient
    {
        private Task? _nextGetPlansWaitsFor;
        private int _getPlansCalledCount;
        private int _unansweredCallCount;
        private int _canceledCallCount;

        /// <summary>Gets or sets a task the next call waits for before it answers; the calls after it answer at once.</summary>
        public Task? NextGetPlansWaitsFor
        {
            get => Volatile.Read(ref _nextGetPlansWaitsFor);
            set => Volatile.Write(ref _nextGetPlansWaitsFor, value);
        }

        /// <summary>Gets or sets a value indicating whether the server never answers a call.</summary>
        public bool NeverAnswersGetPlans { get; set; }

        /// <summary>Gets the number of calls made.</summary>
        public int GetPlansCalledCount => Volatile.Read(ref _getPlansCalledCount);

        /// <summary>Gets the number of calls the server left unanswered.</summary>
        public int UnansweredCallCount => Volatile.Read(ref _unansweredCallCount);

        /// <summary>Gets the number of unanswered calls whose token was canceled, counted in the canceling thread.</summary>
        public int CanceledCallCount => Volatile.Read(ref _canceledCallCount);

        /// <summary>The faked client method.</summary>
        public AsyncUnaryCall<string> GetPlansAsync(string cycle, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _getPlansCalledCount);
            if (NeverAnswersGetPlans)
            {
                _ = cancellationToken.Register(() => Interlocked.Increment(ref _canceledCallCount));
                Interlocked.Increment(ref _unansweredCallCount);
                return GrpcCallBuilder.UntilCanceled<string>(cancellationToken);
            }

            var response = "plans for " + cycle;
            var gate = Interlocked.Exchange(ref _nextGetPlansWaitsFor, null);
            return gate is not null
                ? GrpcCallBuilder.SuccessAfter(gate, response, cancellationToken)
                : GrpcCallBuilder.Success(response);
        }
    }
}
