using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using GrpcAssertions;
using TUnit.Assertions.Exceptions;
using TUnit.Assertions.Extensions;

namespace GrpcAssertions.TUnit.Tests;

/// <summary>A failure caused by an exception keeps it as the inner exception, so the test output shows its stack trace: an
/// exception the assertion did not expect, an <see cref="RpcException"/> with another outcome than expected, and one that
/// ends a stream.</summary>
[Category("Smoke")]
[Timeout(5_000)]
internal sealed class FailureKeepsTheExceptionTests
{
    private static readonly string[] Ab = ["a", "b"];

    [Test]
    public async Task DoesNotThrowGrpcException_KeepsTheException(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        await KeepsAsync<RpcException>(async () => await Assert.That(NotFoundAsync).DoesNotThrowGrpcException());
        await KeepsAsync<InvalidOperationException>(async () => await Assert.That(BrokenAsync).DoesNotThrowGrpcException());
    }

    [Test]
    public async Task ThrowsGrpcException_KeepsTheException(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        await KeepsAsync<InvalidOperationException>(async () => await Assert.That(BrokenAsync).ThrowsGrpcException());
        await KeepsAsync<RpcException>(async () => await Assert.That(NotFoundAsync).ThrowsGrpcException().IsInternal());
        await KeepsAsync<RpcException>(async () => await Assert.That(NotFoundAsync).ThrowsGrpcException().WithDetail("other"));
        await KeepsAsync<RpcException>(async () => await Assert.That(NotFoundAsync).ThrowsGrpcException().WithTrailer("key", "value"));
    }

    [Test]
    public async Task Streams_KeepsTheException(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var faulted = GrpcCallBuilder.ServerStreamingFaulted(StatusCode.Unavailable, Ab, "gone");

        await KeepsAsync<RpcException>(async () => await Assert.That(faulted).Streams(ct).StreamsAtLeast(1));
        await KeepsAsync<InvalidOperationException>(async () => await Assert.That(NoCall).Streams(ct).StreamsAtLeast(0));
    }

    [Test]
    public async Task NoException_LeavesNoInnerException(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var failure = await Assert.That(async () => await Assert.That(static () => Task.CompletedTask).ThrowsGrpcException()).Throws<AssertionException>();

        await Assert.That(failure!.InnerException).IsNull();
    }

    private static async Task KeepsAsync<TException>(Func<Task> assertion)
        where TException : Exception
    {
        var failure = await Assert.That(assertion).Throws<AssertionException>();

        await Assert.That(failure!.InnerException).IsTypeOf<TException>();
    }

    private static Task NotFoundAsync() => Task.FromException(new RpcException(new Status(StatusCode.NotFound, "no order")));

    private static Task BrokenAsync() => Task.FromException(new InvalidOperationException("no channel"));

    private static AsyncServerStreamingCall<string> NoCall() => throw new InvalidOperationException("no channel");
}
