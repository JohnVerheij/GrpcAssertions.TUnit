# GrpcAssertions.TUnit

[![CI](https://github.com/JohnVerheij/GrpcAssertions.TUnit/actions/workflows/ci.yml/badge.svg)](https://github.com/JohnVerheij/GrpcAssertions.TUnit/actions/workflows/ci.yml)
[![CodeQL](https://github.com/JohnVerheij/GrpcAssertions.TUnit/actions/workflows/codeql.yml/badge.svg)](https://github.com/JohnVerheij/GrpcAssertions.TUnit/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/JohnVerheij/GrpcAssertions.TUnit/badge)](https://scorecard.dev/viewer/?uri=github.com/JohnVerheij/GrpcAssertions.TUnit)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/16138/badge)](https://www.bestpractices.dev/projects/16138)
[![codecov](https://codecov.io/gh/JohnVerheij/GrpcAssertions.TUnit/branch/main/graph/badge.svg)](https://codecov.io/gh/JohnVerheij/GrpcAssertions.TUnit)
[![NuGet](https://img.shields.io/nuget/v/GrpcAssertions.TUnit.svg)](https://www.nuget.org/packages/GrpcAssertions.TUnit/)
[![Downloads](https://img.shields.io/nuget/dt/GrpcAssertions.TUnit.svg)](https://www.nuget.org/packages/GrpcAssertions.TUnit/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)

TUnit-native gRPC assertions for .NET tests. Fluent entry points over TUnit's `Assert.That(...)` pipeline for asserting on gRPC call outcomes, with a framework-agnostic core (`GrpcAssertions`) that the TUnit adapter builds on. AOT-compatible, trimmable, no runtime reflection in the assertion path.

> **Scope:** Test projects only. Not intended for production code.

> Part of the **[DotNetAssertions](https://dotnetassertions.dev)** family of assertion extensions for TUnit.

---

## Table of contents

- [Why this package](#why-this-package)
- [Install](#install)
- [Package layout](#package-layout)
- [Namespaces (and a `GlobalUsings.cs` recommendation)](#namespaces-and-a-globalusingscs-recommendation)
- [Quick start](#quick-start)
- [Worked example: a client wrapper over a fake client](#worked-example-a-client-wrapper-over-a-fake-client)
- [Entry points](#entry-points)
- [Failure diagnostics](#failure-diagnostics)
- [Cookbook: common patterns](#cookbook-common-patterns)
  - [Replacing hand-rolled `AsyncUnaryCall<T>` factories](#replacing-hand-rolled-asyncunarycallt-factories)
  - [Fault a call with a non-gRPC exception](#fault-a-call-with-a-non-grpc-exception)
  - [A call that answers later, or never](#a-call-that-answers-later-or-never)
  - [How faithful the fakes are](#how-faithful-the-fakes-are)
  - [When *not* to use `ThrowsGrpcException`](#when-not-to-use-throwsgrpcexception)
  - [Await the call against a generated client](#await-the-call-against-a-generated-client)
  - [Recipes](#recipes)
- [Design notes](#design-notes)
- [Stability intent (pre-1.0)](#stability-intent-pre-10)
- [Roadmap](#roadmap)
- [Family compatibility](#family-compatibility)
- [Pair with](#pair-with)
- [Contributing](#contributing)
- [License](#license)

---

## Why this package

gRPC failures surface as a single `RpcException` carrying a `Status` (a `StatusCode` plus a detail string). Asserting on that with raw `try`/`catch` plus `Assert.That(ex.StatusCode).IsEqualTo(...)` is verbose and easy to get subtly wrong: forgetting to assert that an exception was thrown at all, or matching the wrong status. Typical hand-rolled code:

```csharp
var ex = await Assert.That(() => client.GetOrderAsync(request)).Throws<RpcException>();
await Assert.That(ex!.StatusCode).IsEqualTo(StatusCode.Unavailable);
await Assert.That(ex.Status.Detail).Contains("connection refused");
```

This library collapses that to one chain, and ships the `GrpcCallBuilder` test-double helper that removes the five-parameter `AsyncUnaryCall<T>` constructor every hand-rolled gRPC fake repeats.

## Install

```bash
dotnet add package GrpcAssertions.TUnit
```

**Requirements:** TUnit 1.95.10 or later, .NET 10 or .NET 11. The framework-agnostic `GrpcAssertions` core and its single `Grpc.Core.Api` dependency come transitively. The package is AOT-compatible, trimmable, and uses no runtime reflection in the assertion path.

## Package layout

This repo ships **two** NuGet packages:

| Package | Purpose | Depends on |
|---|---|---|
| [`GrpcAssertions`](https://www.nuget.org/packages/GrpcAssertions/) | Framework-agnostic core: `GrpcCallBuilder` test-double builders, `GrpcOutcomeRendering` failure-message formatting, and `GrpcExceptions` predicates | `Grpc.Core.Api` |
| [`GrpcAssertions.TUnit`](https://www.nuget.org/packages/GrpcAssertions.TUnit/) | TUnit `Assert.That(...)` entry points: `ThrowsGrpcException`, the `StatusCode` shorthands, detail refinements, and `DoesNotThrowGrpcException`. **Most users want this one.** | `GrpcAssertions` + `TUnit.Assertions` + `TUnit.Core` |

You install `GrpcAssertions.TUnit`; `GrpcAssertions` and `Grpc.Core.Api` come transitively. Adapters for other test frameworks (NUnit, xUnit, MSTest) are not planned; the family targets TUnit.

## Namespaces (and a `GlobalUsings.cs` recommendation)

The two packages place types in namespaces with deliberately-different scopes:

| Type / member | Namespace | Auto-imported? |
|---|---|---|
| `ThrowsGrpcException()`, `DoesNotThrowGrpcException()`, `Streams()`, and the generated `IsRpcException()` (entry-point extension methods) | `TUnit.Assertions.Extensions` | **Yes**: TUnit auto-imports |
| `GrpcExceptionAssertion` (the `IsUnavailable()` / `WithDetail()` / `WithTrailer()` chain methods are its instance methods), `GrpcDoesNotThrowAssertion<T>`, `ServerStreamAssertion<T>` (the assertion classes behind the entry points), and `RpcExceptionAssertions` (the source class of `IsRpcException()`) | `GrpcAssertions.TUnit` | **No**: rarely referenced directly |
| `GrpcCallBuilder`, `GrpcExceptions`, `GrpcOutcomeRendering` (test-double builder, predicates, rendering) | `GrpcAssertions` | **No**: needed at the call site; recommended for `GlobalUsings.cs` |
| `RpcException`, `StatusCode`, `Status`, `Metadata` (the gRPC types) | `Grpc.Core` | **No**: needed at the call site; recommended for `GlobalUsings.cs` |

**Recommended:** put the two non-auto-imported namespaces into a single `GlobalUsings.cs` in your test project so every test file sees them without ceremony:

```csharp
global using Grpc.Core;        // StatusCode, RpcException, Status, Metadata
global using GrpcAssertions;   // GrpcCallBuilder, GrpcExceptions, GrpcOutcomeRendering
```

## Quick start

```csharp
// Assert a call faults with a specific status and detail, in one chain:
await Assert.That(() => client.GetOrderAsync(request, ct))
    .ThrowsGrpcException(StatusCode.Unavailable)
    .WithDetailContaining("connection refused", StringComparison.Ordinal);

// Status shorthands read fluently:
await Assert.That(() => client.GetServerInfoAsync(request, ct))
    .ThrowsGrpcException()
    .IsUnimplemented();

// Assert a benign error is swallowed and the call completes:
await Assert.That(() => client.CancelOrderAsync(request, ct))
    .DoesNotThrowGrpcException();

// Build AsyncUnaryCall<T> test doubles without the five-parameter constructor:
var ok = GrpcCallBuilder.Success(new OrderReply());
var bad = GrpcCallBuilder.Faulted<OrderReply>(StatusCode.NotFound, "no such order");
```

## Worked example: a client wrapper over a fake client

The code under test wraps a generated client: it returns the customer of an order, treats `NotFound`
as "no such order", and lets every other failure through.

```csharp
public sealed class OrderLookup(Orders.OrdersClient client)
{
    public async Task<string?> FindCustomerAsync(int orderId, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await client.GetOrderAsync(
                new OrderRequest { Id = orderId }, cancellationToken: cancellationToken);
            return reply.Customer;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
    }
}
```

The fake derives from the generated client, which has a protected parameterless constructor for test
doubles. Every convenience overload of a generated method calls its `CallOptions` overload, so the
fake overrides only that one and returns a call built by `GrpcCallBuilder`:

```csharp
internal sealed class FakeOrdersClient(AsyncUnaryCall<OrderReply> call) : Orders.OrdersClient
{
    public override AsyncUnaryCall<OrderReply> GetOrderAsync(OrderRequest request, CallOptions options)
        => call;
}
```

One test per outcome:

```csharp
[Test]
public async Task FindCustomer_ReturnsTheCustomerOfTheOrder(CancellationToken ct)
{
    var lookup = new OrderLookup(new FakeOrdersClient(
        GrpcCallBuilder.Success(new OrderReply { Customer = "ada" })));

    await Assert.That(await lookup.FindCustomerAsync(42, ct)).IsEqualTo("ada");
}

[Test]
public async Task FindCustomer_TreatsNotFoundAsNoCustomer(CancellationToken ct)
{
    var lookup = new OrderLookup(new FakeOrdersClient(
        GrpcCallBuilder.Faulted<OrderReply>(StatusCode.NotFound, "no such order")));

    var customer = await Assert.That(() => lookup.FindCustomerAsync(42, ct))
        .DoesNotThrowGrpcException();

    await Assert.That(customer).IsNull();
}

[Test]
public async Task FindCustomer_LetsOtherFailuresThrough(CancellationToken ct)
{
    var lookup = new OrderLookup(new FakeOrdersClient(
        GrpcCallBuilder.Faulted<OrderReply>(StatusCode.Unavailable, "connection refused")));

    await Assert.That(() => lookup.FindCustomerAsync(42, ct))
        .ThrowsGrpcException(StatusCode.Unavailable)
        .WithDetailContaining("connection refused", StringComparison.Ordinal);
}
```

The wrapper awaits the call, so `() => lookup.FindCustomerAsync(...)` returns a `Task` that the
assertion awaits. Against the fake or a generated client directly, write
`async () => await client.GetOrderAsync(...)`: an `AsyncUnaryCall<T>` that is returned but not awaited
hides the fault ([details](#await-the-call-against-a-generated-client)).

**Coming from the ASP.NET Core docs?** [Mock a gRPC client](https://learn.microsoft.com/aspnet/core/grpc/test-client)
builds the call with `CallHelpers.CreateAsyncUnaryCall`, an `internal` helper from the grpc-dotnet
examples that each test project copies. `GrpcCallBuilder.Success(response)` and
`GrpcCallBuilder.Faulted<T>(statusCode)` are the packaged equivalents, with detail, headers, trailers
and server streaming on top, and they work with a mocking library the same way:
`.Returns(GrpcCallBuilder.Success(new HelloReply { Message = "Test" }))`.

## Entry points

Delegate assertions, on `Assert.That(() => client.Method(...))` (auto-imported from `TUnit.Assertions.Extensions`):

| Entry point | Behavior |
|---|---|
| `ThrowsGrpcException()` | Asserts the call throws a gRPC `RpcException` of any status. Returns a chain. |
| `ThrowsGrpcException(StatusCode expected)` | Asserts the call throws an `RpcException` with the given status. Returns a chain. |
| `DoesNotThrowGrpcException()` | Asserts the call completes without throwing. Any thrown exception fails the assertion: an `RpcException` is rendered as its status code and detail, any other exception by type name and message. |

Chain off `ThrowsGrpcException()` to refine. Chain the status shorthands off the no-argument `ThrowsGrpcException()`; a status can be set once (through the argument or through one shorthand), and setting it a second time throws `InvalidOperationException`:

| Chain method | Behavior |
|---|---|
| `IsOk()`, `IsCancelled()`, `IsInvalidArgument()`, `IsDeadlineExceeded()`, `IsNotFound()`, `IsAlreadyExists()`, `IsPermissionDenied()`, `IsResourceExhausted()`, `IsFailedPrecondition()`, `IsAborted()`, `IsUnimplemented()`, `IsInternal()`, `IsUnavailable()`, `IsUnauthenticated()` | Assert the status equals the corresponding `StatusCode`. |
| `WithDetail(string)` | Assert `Status.Detail` exactly equals the string (ordinal). A `null` detail counts as empty. |
| `WithDetailContaining(string, StringComparison)` | Assert `Status.Detail` contains the substring using the given comparison. A `null` detail counts as empty, so the assertion fails (or passes for the empty substring) instead of throwing. |
| `WithTrailer(string key, string value)` *(v0.2.0+)* | Assert the exception's `Trailers` contain a text entry at `key` equal to `value` (ordinal). Keys match case-insensitively (gRPC lowercases keys). |
| `WithTrailer(string key, ReadOnlySpan<byte> value)` *(v0.2.0+)* | Assert the exception's `Trailers` contain a binary (`-bin`) entry at `key` whose bytes equal `value`. A `byte[]` converts implicitly. |

Exception discriminator, on a caught `Exception`:

| Entry point | Behavior |
|---|---|
| `IsRpcException()` | Asserts the exception is a gRPC `RpcException`. The failure message names the actual exception type (`but it was InvalidOperationException`). A `null` exception fails the assertion, as `GrpcExceptions.IsRpcException(null)` returns `false`. |

Server-streaming assertions *(v0.3.0+)*, on `Assert.That(call)` where `call` is an `AsyncServerStreamingCall<T>`:

| Entry point / chain method | Behavior |
|---|---|
| `Streams(CancellationToken = default)` | Begins a server-streaming assertion. Reads the response stream once when awaited; returns a chain. A stream that faults mid-read fails with the partial count and the rendered gRPC outcome. The fake stream is single-pass: a second `Streams()` on the same call finds it already drained. |
| `StreamsAtLeast(int)` / `StreamsExactly(int)` | Assert the response count is at least / exactly the given value. |
| `StreamContains(Func<T, bool>)` | Assert at least one streamed response matches the predicate. The predicate's source text is captured for the failure message. |
| `AndStreamItems(Func<IReadOnlyList<T>, Task>)` | Run follow-on assertions against the materialized responses after the count and content expectations pass, without re-reading the stream. |

Framework-agnostic core (`GrpcAssertions` namespace), for test doubles and non-TUnit consumers:

| Core API | Behavior |
|---|---|
| `GrpcCallBuilder.Success<T>(T response)` / `Success<T>(T, Metadata?, Metadata?)` *(v0.2.0+)* | Builds a successful `AsyncUnaryCall<T>` (response, optional response headers and trailers, terminal `OK`). The trailers accessor returns a stable instance. |
| `GrpcCallBuilder.Faulted<T>(RpcException)` / `Faulted<T>(StatusCode, string?)` / `Faulted<T>(StatusCode, string?, Metadata)` *(v0.2.0+)* | Builds a faulted `AsyncUnaryCall<T>` surfacing the exception's status and trailers. |
| `GrpcCallBuilder.Faulted<T>(Exception)` | Builds a faulted `AsyncUnaryCall<T>` whose response task throws that exception itself (a fault outside gRPC, such as a `TimeoutException`). An `RpcException` behaves as in its own overload. See [Fault a call with a non-gRPC exception](#fault-a-call-with-a-non-grpc-exception). |
| `GrpcCallBuilder.SuccessAfter<T>(Task gate, T response, CancellationToken = default)` *(v0.5.0+)* | Builds a pending `AsyncUnaryCall<T>` that answers with the response once the gate task completes, so a test can hold the code under test at the call. A gate that faults fails the call with its exception; the caller's token or disposal ends a waiting call with `StatusCode.Cancelled`, as a real client does. See [A call that answers later, or never](#a-call-that-answers-later-or-never). |
| `GrpcCallBuilder.UntilCanceled<T>(CancellationToken)` *(v0.5.0+)* | Builds a pending `AsyncUnaryCall<T>` the server never answers: it ends only when the caller's token is canceled (or the call is disposed), with `StatusCode.Cancelled`, as a real client reports it. |
| `GrpcCallBuilder.ServerStreaming<T>(IEnumerable<T> responses)` *(v0.3.0+)* | Builds a successful `AsyncServerStreamingCall<T>` whose response stream yields the responses in order then ends with a terminal `OK`. |
| `GrpcCallBuilder.ServerStreamingFaulted<T>(StatusCode, IEnumerable<T> responses, string? detail = null)` *(v0.3.0+)* | Builds an `AsyncServerStreamingCall<T>` that yields the responses then throws an `RpcException` on the next read. |
| `GrpcExceptions.IsRpcException(Exception?)` | `true` when the argument is a gRPC `RpcException`; `false` for `null` or any other type. |
| `GrpcOutcomeRendering.Describe(RpcException)` | Renders `RpcException with StatusCode X, Detail "..."` for failure messages. |

## Failure diagnostics

A failed `ThrowsGrpcException` or `DoesNotThrowGrpcException` that caught an `RpcException` renders its actual outcome (status and detail, plus the trailers when a trailer expectation fails) alongside the expectation. A status mismatch:

```text
Expected the gRPC call to throw an RpcException with StatusCode Unavailable
but it threw RpcException with StatusCode Internal, Detail "Unhandled exception in pipeline"
```

A call that should have thrown but completed:

```text
Expected the gRPC call to throw an RpcException
but no exception was thrown
```

A `DoesNotThrowGrpcException()` that faulted:

```text
Expected the gRPC call not to throw an RpcException
but it threw RpcException with StatusCode Unavailable, Detail "connection refused"
```

The actual `Status.Detail` in the failure message is truncated at `GrpcOutcomeRendering.MaxDetailLength` (200 UTF-16 code units) with a horizontal-ellipsis suffix, so a verbose server detail does not bury the rest of the message. The cut never splits a surrogate pair: when an emoji or another supplementary character straddles the limit, it is dropped whole and the rendered detail is one unit shorter. The expected detail and trailer values are not truncated.

A carriage return or line feed in a status detail, an exception message, or a trailer key or value (actual or expected) is rendered as the two characters backslash and `r` or `n`, so each clause of a failure message stays on one line.

The exception behind a failure is its inner exception, so the test output also shows it after the message, with its stack trace and the full status detail as the server sent it.

## Cookbook: common patterns

### Replacing hand-rolled `AsyncUnaryCall<T>` factories

The single highest-value use of `GrpcCallBuilder` is deleting the fake-client constructor boilerplate. A generated gRPC client method returns `AsyncUnaryCall<T>`, and its public constructor takes five arguments: the response task, a response-headers task, a status accessor, a trailers accessor, and a dispose callback. Every hand-rolled client fake repeats that shape for every method.

Before, a fake that returns a canned response or faults on demand:

```csharp
public sealed class FakeGreeterClient : Greeter.GreeterClient
{
    private readonly bool _fail;
    private readonly MyResponse _reply;

    public FakeGreeterClient(MyResponse reply, bool fail = false) => (_reply, _fail) = (reply, fail);

    public override AsyncUnaryCall<MyResponse> SayHelloAsync(MyRequest request, CallOptions options)
    {
        if (_fail)
        {
            var ex = new RpcException(new Status(StatusCode.Unavailable, "server down"));
            return new AsyncUnaryCall<MyResponse>(
                Task.FromException<MyResponse>(ex),
                Task.FromResult(new Metadata()),
                () => ex.Status,
                () => ex.Trailers,
                () => { });
        }

        return new AsyncUnaryCall<MyResponse>(
            Task.FromResult(_reply),
            Task.FromResult(new Metadata()),
            () => new Status(StatusCode.OK, string.Empty),
            () => new Metadata(),
            () => { });
    }
}
```

After:

```csharp
public sealed class FakeGreeterClient : Greeter.GreeterClient
{
    private readonly bool _fail;
    private readonly MyResponse _reply;

    public FakeGreeterClient(MyResponse reply, bool fail = false) => (_reply, _fail) = (reply, fail);

    public override AsyncUnaryCall<MyResponse> SayHelloAsync(MyRequest request, CallOptions options)
        => _fail ? GrpcCallBuilder.Faulted<MyResponse>(StatusCode.Unavailable, "server down")
                 : GrpcCallBuilder.Success(_reply);
}
```

`Success<T>(T)` infers `T` from the response argument, so `GrpcCallBuilder.Success(_reply)` needs no type argument. `Faulted<T>(RpcException)` and `Faulted<T>(StatusCode, string?)` cannot infer `T` (the response type appears only in the return), so name it explicitly: `GrpcCallBuilder.Faulted<MyResponse>(...)`.

To fault with a pre-built `RpcException` (for example to attach trailers), use the `Faulted<T>(RpcException)` overload. The exception's trailers come through on the call:

```csharp
var trailers = new Metadata { { "retry-after", "5" } };
var ex = new RpcException(new Status(StatusCode.NotFound, "no such greeting"), trailers);
using var call = GrpcCallBuilder.Faulted<MyResponse>(ex);

await Assert.That(call.GetTrailers().GetValue("retry-after")).IsEqualTo("5");
```

When you do not need your own exception, `Faulted<T>(StatusCode, string?, Metadata)` is the direct route:
`GrpcCallBuilder.Faulted<MyResponse>(StatusCode.NotFound, "no such greeting", trailers)`.

### Fault a call with a non-gRPC exception

A real client turns a transport failure into an `RpcException`, but code under test must also survive an exception that did not come from gRPC at all, such as a `TimeoutException` or an `ObjectDisposedException` after a channel swap. `Faulted<T>(Exception)` fails a call with any exception in one line:

```csharp
using var call = GrpcCallBuilder.Faulted<OrderReply>(new TimeoutException("too slow"));

await Assert.That(async () => await call).Throws<TimeoutException>();
```

The response task throws the exception itself, not wrapped. The response headers are empty, the trailers are one empty `Metadata` that the accessor returns on every call, and the status is `Unknown` with the exception message (`StatusCode.Cancelled` for an `OperationCanceledException`, the status a real client reports for a canceled call). The response task is faulted, never canceled, even for an `OperationCanceledException`: that matches a real client with `GrpcChannelOptions.ThrowOperationCanceledOnCancellation` set, whereas a real client by default faults with an `RpcException` with `StatusCode.Cancelled`, which `Faulted<T>(StatusCode.Cancelled)` builds. An `RpcException` passed through this overload behaves exactly as in `Faulted<T>(RpcException)`, so a variable typed `Exception` is safe to pass. `ThrowsGrpcException()` over such a call fails with `it threw TimeoutException: too slow`, because the exception is not an `RpcException`.

### A call that answers later, or never

Some tests need the code under test to wait at a call: to see what it does meanwhile, to let a second caller in, or to let a time budget run out. `SuccessAfter` answers once a gate task completes, and `UntilCanceled` never answers. Both take the token of the faked method, so the caller's cancellation ends the call as it ends a real one. The token argument of `SuccessAfter` is optional: omit it (or pass `CancellationToken.None`) when the scenario is that the server had already sent the answer when the caller gave up. The call still answers when the gate opens, and the caller's token does not end it.

```csharp
internal sealed class GatedOrdersClient(Task gate, OrderReply reply) : Orders.OrdersClient
{
    public override AsyncUnaryCall<OrderReply> GetOrderAsync(OrderRequest request, CallOptions options)
        => GrpcCallBuilder.SuccessAfter(gate, reply, options.CancellationToken);
}

internal sealed class HangingOrdersClient : Orders.OrdersClient
{
    public override AsyncUnaryCall<OrderReply> GetOrderAsync(OrderRequest request, CallOptions options)
        => GrpcCallBuilder.UntilCanceled<OrderReply>(options.CancellationToken);
}
```

The test holds the caller at the call and releases it when it is ready:

```csharp
[Test]
public async Task FindCustomer_WaitsForTheServersAnswer(CancellationToken ct)
{
    var answer = new TaskCompletionSource();
    var lookup = new OrderLookup(new GatedOrdersClient(answer.Task, new OrderReply { Customer = "ada" }));

    var finding = lookup.FindCustomerAsync(42, ct);
    await Assert.That(finding.IsCompleted).IsFalse();

    answer.SetResult();
    await Assert.That(await finding).IsEqualTo("ada");
}

[Test]
public async Task FindCustomer_GivesUpWhenItsBudgetRunsOut(CancellationToken ct)
{
    var lookup = new OrderLookup(new HangingOrdersClient());
    using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
    budget.CancelAfter(TimeSpan.FromMilliseconds(50));

    await Assert.That(() => lookup.FindCustomerAsync(42, budget.Token))
        .ThrowsGrpcException(StatusCode.Cancelled)
        .WithDetail("Call canceled by the client.");
}
```

- **The gate decides the outcome.** `answer.SetResult()` answers with the response. `answer.SetException(new RpcException(...))` fails the call later with that status and trailers, and any other exception fails it as [`Faulted<T>(Exception)`](#fault-a-call-with-a-non-grpc-exception) does. `answer.SetCanceled()` fails the call with a `TaskCanceledException` and `StatusCode.Cancelled`.
- **A waiting call behaves as a real one.** `GetStatus()` and `GetTrailers()` throw `InvalidOperationException` until the call ends, and the response headers arrive with the answer. When the caller's token is canceled, the response and headers tasks fail with an `RpcException` with `StatusCode.Cancelled` and the detail `Call canceled by the client.`; disposing the call does the same with `gRPC call disposed.`. In both cases `GetStatus()` returns that status and `GetTrailers()` keeps throwing, as with a real client. A token that is already canceled ends the call at once, also when the gate has already completed. A fault of the response or headers that the caller never awaits raises no `TaskScheduler.UnobservedTaskException`. A gate keeps no ended call alive, so one gate can serve many calls, also one that never completes.
- **The call ends once.** After its end, neither the gate, the token nor disposal changes it.
- **Counting calls stays in the fake.** To count the calls the server left waiting, or the cancels, register on the token in the fake before returning the call; the registration runs in the thread that cancels the token.

### How faithful the fakes are

The builders imitate the shape of a real call, not every detail of its life cycle:

- A successful or faulted unary call completes immediately. The trailers accessor returns the same `Metadata` instance on every call, as a real client does.
- The server-streaming builders materialize the responses when the call is built, so a lazy sequence is enumerated once, at build time, and the stream can be read once.
- The status and trailers of a call that is built complete (`Success`, `Faulted`, and the server-streaming builders) are available at once. A real client throws `InvalidOperationException` from `GetStatus()` and `GetTrailers()` until the call completes, and these fakes do not reproduce that.
- The pending calls (`SuccessAfter`, `UntilCanceled`) do: while they wait, and when the caller's token or disposal ends them, their status, trailers, headers and exceptions are those a real `Grpc.Net.Client` call reports. When the gate of `SuccessAfter` answers or fails the call, its response headers are empty, where a real server sends a few of its own.
- `MoveNext` on the fake stream with a canceled token returns a canceled task, so awaiting it throws `OperationCanceledException`. A real client by default surfaces an `RpcException` with `StatusCode.Cancelled` there, so a wrapper that translates cancellation is better tested against the real client.

### When *not* to use `ThrowsGrpcException`

`ThrowsGrpcException(code)` asserts the call threw an `RpcException` carrying a given status. That is the right contract for "the wrapper translates a failure into this status." It is the wrong contract for a test that asserts the wrapper rethrows the *same* `RpcException` instance it received: matching the status code is weaker than asserting reference identity, so migrating such a test to `ThrowsGrpcException(code)` would silently weaken it.

Identity-propagation tests stay on `Throws<RpcException>()` plus `IsSameReferenceAs`:

```csharp
// A fake that faults every call with the exact exception it is given.
internal sealed class ThrowingGreeterClient(RpcException thrown) : Greeter.GreeterClient
{
    public override AsyncUnaryCall<MyResponse> SayHelloAsync(MyRequest request, CallOptions options)
        => GrpcCallBuilder.Faulted<MyResponse>(thrown);
}

// GreeterWrapper stands for your code under test: a wrapper whose SayHelloAsync awaits the generated client.
var thrown = new RpcException(new Status(StatusCode.Internal, "boom"));
var sut = new GreeterWrapper(new ThrowingGreeterClient(thrown));

var caught = await Assert.That(() => sut.SayHelloAsync(request, ct)).Throws<RpcException>();
await Assert.That(caught!).IsSameReferenceAs(thrown);
```

The point is that the exact instance propagated unchanged: same status, same trailers, same stack, no re-wrapping. Use `ThrowsGrpcException(code)` when you care that the *status* is correct; keep `Throws<RpcException>()` + `IsSameReferenceAs` when you care that the *instance* is preserved.

### Await the call against a generated client

The delegate forms in this README assume `client` is a wrapper whose method returns a `Task` (or `Task<T>`), which the assertion awaits. A *generated* gRPC client is different: its `XAsync` method returns `AsyncUnaryCall<T>`, and the failure lives in the call's `ResponseAsync`, not in constructing the call. A delegate that just returns the call is not awaited, so the fault never surfaces: `ThrowsGrpcException` reports "no exception was thrown" and `DoesNotThrowGrpcException` passes for the wrong reason.

```csharp
// Footgun: the AsyncUnaryCall is returned but never awaited, so a faulted call looks like success.
await Assert.That(() => generatedClient.GetOrderAsync(request)).ThrowsGrpcException();

// Correct: await the call, or assert on its ResponseAsync.
await Assert.That(async () => await generatedClient.GetOrderAsync(request)).ThrowsGrpcException();
await Assert.That(() => generatedClient.GetOrderAsync(request).ResponseAsync).ThrowsGrpcException();
```

This package is built for testing client *wrappers* (which return `Task`), so the wrapper examples above need no change; the note matters only when you assert directly against a raw generated client.

### Recipes

**Assert a specific failure, status and detail in one chain:**

```csharp
await Assert.That(() => client.GetOrderAsync(request, ct))
    .ThrowsGrpcException(StatusCode.InvalidArgument)
    .WithDetailContaining("field 'id' is required", StringComparison.Ordinal);
```

**Assert any gRPC failure without pinning the status** (when the status is environment-dependent):

```csharp
await Assert.That(() => client.GetOrderAsync(request, ct)).ThrowsGrpcException();
```

**Probe a failure and log its status** (awaiting a passing chain yields the `RpcException`):

```csharp
var observed = await Assert.That(() => client.GetOrderAsync(request, ct))
    .ThrowsGrpcException();
TestContext.Current?.OutputWriter.WriteLine($"gRPC call failed with {observed!.StatusCode}");
```

**Assert a benign-error swallow** (the client catches a known `RpcException` and completes):

```csharp
await Assert.That(() => client.CancelOrderAsync(request, ct)).DoesNotThrowGrpcException();
```

**Remove the five-parameter constructor from a gRPC client fake:**

```csharp
// before: new AsyncUnaryCall<OrderReply>(Task.FromResult(reply), Task.FromResult(new Metadata()),
//             () => new Status(StatusCode.OK, ""), () => new Metadata(), () => { });
// after:
internal sealed class SwitchableOrdersClient(OrderReply reply, bool fail) : Orders.OrdersClient
{
    public override AsyncUnaryCall<OrderReply> GetOrderAsync(OrderRequest request, CallOptions options)
        => fail ? GrpcCallBuilder.Faulted<OrderReply>(StatusCode.Unavailable, "server down")
                : GrpcCallBuilder.Success(reply);
}
```

**Discriminate a caught exception before inspecting it:**

```csharp
var caught = await Assert.That(() => client.GetOrderAsync(request, ct)).Throws<Exception>();
await Assert.That(caught!).IsRpcException();
```

## Design notes

- **Assertions on delegates, not on `RpcException` instances.** The primary entry point is `Assert.That(() => client.Method(...))`. The library executes the call and inspects the thrown `RpcException`, cleaner than catching the exception in the test. For `ThrowsGrpcException`, a non-`RpcException` throw, or nothing thrown, fails the assertion rather than the test (for `DoesNotThrowGrpcException`, nothing thrown passes).
- **`Grpc.Core.Api` only.** The package depends on `Grpc.Core.Api` (the minimal API surface containing `RpcException`, `StatusCode`, `Status`, `Metadata`), not `Grpc.Net.Client` or `Google.Protobuf`, so it works with any gRPC implementation. The dependency is intrinsic: the public surface is typed against the consumer's real `RpcException`, so a home-grown enum would not compile against thrown exceptions.
- **No Protobuf dependency.** The library asserts on gRPC transport-level outcomes (status, detail), not on Protobuf message structure. Assert on response message fields with standard TUnit assertions on the deserialized response object.
- **Explicit `StringComparison` on detail assertions.** `WithDetailContaining` requires a `StringComparison`, matching the convention across the assertion family. `WithDetail` is exact and ordinal.
- **`GrpcCallBuilder` is test infrastructure, not an assertion.** It builds `AsyncUnaryCall<T>` and `AsyncServerStreamingCall<T>` instances for fakes and lives in the framework-agnostic core, so a non-TUnit adapter can reuse it. The builder methods guard their reference arguments with `ArgumentNullException.ThrowIfNull`, unlike hand-rolled fakes that dereference null later.
- **No runtime reflection** in the assertion path; AOT-clean and trimmable.

## Stability intent (pre-1.0)

Every release through 1.0 is **additive** in its public API. The public API of both assemblies is pinned by a snapshot test (`PublicApiTests`) that fails on any change to a public type, member, signature, attribute, or visibility, and `EnablePackageValidation` strict-mode ApiCompat validates each release against its previous baseline at pack time. New surface is added; existing surface is not reshaped within a 0.x line. Corrections to failure-message text and to how a fake behaves are not API changes: the CHANGELOG lists each one. The 1.0.0 release locks the SemVer contract.

## Roadmap

Scoped to what real consumer suites use; later minor releases add surface as demand appears. All additive.

- **When a real call site needs it**: a server-side call-context builder, for unit-testing service implementations without a host (the suites observed so far test their services end to end, through a host), and dedicated deadline and cancellation assertions (`ThrowsDeadlineExceeded`, `ThrowsCancelled`, `CompletesWithin`). Today `ThrowsGrpcException(StatusCode.DeadlineExceeded)` and the `IsDeadlineExceeded()` and `IsCancelled()` shorthands cover the observed use.
- **1.0.0**: stable SemVer contract, full snapshot coverage, and an optional `GrpcAssertions.Analyzers` package.

## Family compatibility

The nine assertion-family packages: `LogAssertions.TUnit`, `TimeAssertions.TUnit`, `SnapshotAssertions.TUnit`, `MathAssertions.TUnit`, `JsonAssertions.TUnit`, `SseAssertions.TUnit`, `GrpcAssertions.TUnit`, `TracingAssertions.TUnit`, and `MetricsAssertions.TUnit`: release independently and target the same .NET target frameworks at any moment (every .NET version in Microsoft support, never an end-of-life one; see the [TFM policy in CONVENTIONS.md](CONVENTIONS.md#tfm-policy) for the schedule). **Mix versions freely.** Each package ships under SemVer with `EnablePackageValidation` strict-mode ApiCompat against its previous baseline, so binary breaks within a version line are caught at pack time.

For per-package release notes:
- [LogAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/LogAssertions.TUnit/blob/main/CHANGELOG.md)
- [TimeAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/TimeAssertions.TUnit/blob/main/CHANGELOG.md)
- [SnapshotAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/SnapshotAssertions.TUnit/blob/main/CHANGELOG.md)
- [MathAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/MathAssertions.TUnit/blob/main/CHANGELOG.md)
- [JsonAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/JsonAssertions.TUnit/blob/main/CHANGELOG.md)
- [SseAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/SseAssertions.TUnit/blob/main/CHANGELOG.md)
- [GrpcAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/GrpcAssertions.TUnit/blob/main/CHANGELOG.md)
- [TracingAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/TracingAssertions.TUnit/blob/main/CHANGELOG.md)
- [MetricsAssertions.TUnit CHANGELOG](https://github.com/JohnVerheij/MetricsAssertions.TUnit/blob/main/CHANGELOG.md)

## Pair with

- **[`LogAssertions.TUnit`](https://www.nuget.org/packages/LogAssertions.TUnit/)**: fluent log assertions over `Microsoft.Extensions.Logging.Testing.FakeLogCollector`.
- **[`TimeAssertions.TUnit`](https://www.nuget.org/packages/TimeAssertions.TUnit/)**: `TimeProvider`-aware time assertions and cross-cutting `.WithinTimeBudget(...)` chain methods.
- **[`SnapshotAssertions.TUnit`](https://www.nuget.org/packages/SnapshotAssertions.TUnit/)**: text-snapshot assertions for API-surface tests and similar deterministic-string scenarios. Coexists with Verify; covers the 80% case without coverage friction.
- **[`MathAssertions.TUnit`](https://www.nuget.org/packages/MathAssertions.TUnit/)**: tolerance-aware fluent assertions over numeric and geometric types (vectors, quaternions, matrices, planes, complex numbers, arrays).
- **[`JsonAssertions.TUnit`](https://www.nuget.org/packages/JsonAssertions.TUnit/)**: fluent JSON assertions over `System.Text.Json`, HTTP response bodies (including RFC 7807 ProblemDetails), and source-generated `JsonSerializerContext` registration.
- **[`SseAssertions.TUnit`](https://www.nuget.org/packages/SseAssertions.TUnit/)**: Server-Sent Events wire-format and stream assertions over HTTP response bodies, streams, and strings.
- **[`TracingAssertions.TUnit`](https://www.nuget.org/packages/TracingAssertions.TUnit/)**: fluent OpenTelemetry distributed-tracing (`Activity` / span) assertions: operation name, tags, status, kind, events, and parent/child, root and same-trace relationships, captured via a raw `ActivityListener` with no OpenTelemetry SDK dependency.
- **[`MetricsAssertions.TUnit`](https://www.nuget.org/packages/MetricsAssertions.TUnit/)**: fluent assertions over `System.Diagnostics.Metrics` instruments (counters, histograms, gauges), built on `MetricCollector`.

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for the build, test, and snapshot-acceptance workflow, and [CONVENTIONS.md](CONVENTIONS.md) for the family-wide structure and policy. By participating you agree to the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

[MIT](LICENSE). Takes a single runtime dependency on `Grpc.Core.Api` (Apache-2.0).
