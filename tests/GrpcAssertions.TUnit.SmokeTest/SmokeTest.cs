using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using GrpcAssertions;
using TUnit.Core;

namespace Smoke.Consumer;

/// <summary>
/// External-consumer smoke test that verifies the just-packed GrpcAssertions.TUnit NuGet package
/// can be consumed from a deliberately-different namespace (<c>Smoke.Consumer</c>) without leaking
/// into GrpcAssertions.TUnit's internals. Compiles + runs against the local-feed version pinned in
/// <c>NuGet.config</c>, never the in-repo ProjectReference. This is the last CI step before release
/// and the canary that proves the packed nupkg is a usable consumer artifact (including the
/// transitive Grpc.Core.Api dependency).
/// </summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class SmokeTest
{
    [Test]
    public async Task ConsumesGrpcExceptionsFromCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception exception = new RpcException(new Status(StatusCode.Unavailable, "down"));

        await Assert.That(GrpcExceptions.IsRpcException(exception)).IsTrue();
    }

    [Test]
    public async Task ConsumesIsRpcExceptionFromAdapter(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception exception = new RpcException(new Status(StatusCode.NotFound, "missing"));

        await Assert.That(exception).IsRpcException();
    }

    [Test]
    public async Task WorkedExampleSuccessResolvesAndPasses(CancellationToken cancellationToken)
    {
        var lookup = new OrderLookup(new FakeOrdersClient(
            GrpcCallBuilder.Success(new OrderReply { Customer = "ada" })));

        await Assert.That(await lookup.FindCustomerAsync(42, cancellationToken)).IsEqualTo("ada");
    }

    [Test]
    public async Task WorkedExampleSwallowedNotFoundResolvesAndPasses(CancellationToken cancellationToken)
    {
        var lookup = new OrderLookup(new FakeOrdersClient(
            GrpcCallBuilder.Faulted<OrderReply>(StatusCode.NotFound, "no such order")));

        var customer = await Assert.That(() => lookup.FindCustomerAsync(42, cancellationToken))
            .DoesNotThrowGrpcException();

        await Assert.That(customer).IsNull();
    }

    [Test]
    public async Task WorkedExamplePassedThroughFailureResolvesAndPasses(CancellationToken cancellationToken)
    {
        var lookup = new OrderLookup(new FakeOrdersClient(
            GrpcCallBuilder.Faulted<OrderReply>(StatusCode.Unavailable, "connection refused")));

        await Assert.That(() => lookup.FindCustomerAsync(42, cancellationToken))
            .ThrowsGrpcException(StatusCode.Unavailable)
            .WithDetailContaining("connection refused", StringComparison.Ordinal);
    }

    [Test]
    public async Task GatedCallResolvesAndAnswersWhenReleased(CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource();
        var lookup = new OrderLookup(new FakeOrdersClient(
            GrpcCallBuilder.SuccessAfter(answer.Task, new OrderReply { Customer = "ada" }, cancellationToken)));

        var finding = lookup.FindCustomerAsync(42, cancellationToken);
        await Assert.That(finding.IsCompleted).IsFalse();
        answer.SetResult();

        await Assert.That(await finding).IsEqualTo("ada");
    }

    [Test]
    public async Task UnansweredCallResolvesAndEndsWhenCanceled(CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var lookup = new OrderLookup(new FakeOrdersClient(GrpcCallBuilder.UntilCanceled<OrderReply>(budget.Token)));

        var finding = lookup.FindCustomerAsync(42, budget.Token);
        await budget.CancelAsync();

        await Assert.That(async () => await finding)
            .ThrowsGrpcException(StatusCode.Cancelled)
            .WithDetail("Call canceled by the client.");
    }
}
