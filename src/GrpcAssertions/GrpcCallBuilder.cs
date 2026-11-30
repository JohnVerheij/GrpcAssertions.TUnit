using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;

namespace GrpcAssertions;

/// <summary>
/// Builds <see cref="AsyncUnaryCall{TResponse}"/> instances for gRPC client test doubles,
/// eliminating the five-parameter constructor that every hand-rolled fake repeats. These are
/// test-infrastructure helpers, not assertions, so they live in the framework-agnostic core
/// <c>GrpcAssertions</c> package rather than the TUnit adapter.
/// </summary>
public static class GrpcCallBuilder
{
    /// <summary>
    /// Builds a successful <see cref="AsyncUnaryCall{TResponse}"/> that completes with
    /// <paramref name="response"/>, empty response headers and trailers, and a terminal
    /// <see cref="StatusCode.OK"/> status: the unary-call shape a generated gRPC client
    /// returns on success.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="response">The response the call completes with. Must not be null.</param>
    /// <returns>A completed, successful <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> Success<TResponse>(TResponse response)
        => Success(response, responseHeaders: null, trailers: null);

    /// <summary>
    /// Builds a successful <see cref="AsyncUnaryCall{TResponse}"/> that completes with
    /// <paramref name="response"/> and the supplied response headers and trailers, and a terminal
    /// <see cref="StatusCode.OK"/> status. A null <paramref name="responseHeaders"/> or
    /// <paramref name="trailers"/> is treated as empty metadata. The trailers accessor returns the
    /// same <see cref="Metadata"/> instance on every call, matching a real client.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="response">The response the call completes with. Must not be null.</param>
    /// <param name="responseHeaders">The response headers, or null for empty headers.</param>
    /// <param name="trailers">The response trailers, or null for empty trailers.</param>
    /// <returns>A completed, successful <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> Success<TResponse>(TResponse response, Metadata? responseHeaders, Metadata? trailers)
    {
        ArgumentNullException.ThrowIfNull(response);

        var headers = responseHeaders ?? new Metadata();
        var callTrailers = trailers ?? new Metadata();
        return new AsyncUnaryCall<TResponse>(
            Task.FromResult(response),
            Task.FromResult(headers),
            static () => new Status(StatusCode.OK, string.Empty),
            () => callTrailers,
            static () => { });
    }

    /// <summary>
    /// Builds a faulted <see cref="AsyncUnaryCall{TResponse}"/> whose response task throws
    /// <paramref name="exception"/>, surfacing the exception's <see cref="RpcException.Status"/>
    /// and <see cref="RpcException.Trailers"/> through the call's status and trailers accessors.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="exception">The exception the call faults with. Must not be null.</param>
    /// <returns>A faulted <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> Faulted<TResponse>(RpcException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return new AsyncUnaryCall<TResponse>(
            Task.FromException<TResponse>(exception),
            Task.FromResult(new Metadata()),
            () => exception.Status,
            () => exception.Trailers,
            static () => { });
    }

    /// <summary>
    /// Builds a faulted <see cref="AsyncUnaryCall{TResponse}"/> whose response task throws
    /// <paramref name="exception"/> itself, not wrapped: the one-line fake for a fault outside gRPC, such as a
    /// <see cref="TimeoutException"/> or an <see cref="ObjectDisposedException"/>. An
    /// <see cref="RpcException"/> passed through this overload behaves exactly as in
    /// <see cref="Faulted{TResponse}(RpcException)"/>, so a variable typed <see cref="Exception"/> is safe to pass.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="exception">The exception the call faults with. Must not be null.</param>
    /// <returns>A faulted <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <remarks>
    /// For any exception other than an <see cref="RpcException"/> the response headers are one empty
    /// <see cref="Metadata"/>, the trailers accessor returns one stable empty <see cref="Metadata"/>, and the status
    /// is <see cref="StatusCode.Cancelled"/> for an <see cref="OperationCanceledException"/> (the status a real client
    /// reports for a canceled call) and <see cref="StatusCode.Unknown"/> (the status a gRPC server gives an unhandled
    /// exception) for every other type, with the exception message as detail. The response task is faulted, never
    /// canceled, even for an <see cref="OperationCanceledException"/>: that matches a real client with
    /// <c>GrpcChannelOptions.ThrowOperationCanceledOnCancellation</c> set, whose response task faults with the
    /// <see cref="OperationCanceledException"/>, whereas a real client by default faults with an
    /// <see cref="RpcException"/> carrying <see cref="StatusCode.Cancelled"/> (use
    /// <see cref="Faulted{TResponse}(StatusCode, string?)"/> for that). A real client never surfaces any other raw
    /// non-gRPC exception from <c>ResponseAsync</c>; it wraps the exception in an <see cref="RpcException"/>, so this
    /// overload is for testing code that must survive such an exception, not for imitating a client.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> Faulted<TResponse>(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is RpcException rpcException)
        {
            return Faulted<TResponse>(rpcException);
        }

        var status = StatusFor(exception);
        var trailers = new Metadata();
        return new AsyncUnaryCall<TResponse>(
            Task.FromException<TResponse>(exception),
            Task.FromResult(new Metadata()),
            () => status,
            () => trailers,
            static () => { });
    }

    /// <summary>
    /// Builds a faulted <see cref="AsyncUnaryCall{TResponse}"/> from a status code and detail,
    /// the most common faulted-call shape in tests: a convenience over
    /// <see cref="Faulted{TResponse}(RpcException)"/> that constructs the
    /// <see cref="RpcException"/> for the caller.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="statusCode">The gRPC status code to fault with.</param>
    /// <param name="detail">The status detail message. A null value is treated as an empty string.</param>
    /// <returns>A faulted <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    public static AsyncUnaryCall<TResponse> Faulted<TResponse>(StatusCode statusCode, string? detail = null)
        => Faulted<TResponse>(new RpcException(new Status(statusCode, detail ?? string.Empty)));

    /// <summary>
    /// Builds a faulted <see cref="AsyncUnaryCall{TResponse}"/> from a status code, detail, and
    /// response <paramref name="trailers"/>. The trailers are attached to the constructed
    /// <see cref="RpcException"/>, so they surface through the call's trailers accessor and through
    /// <see cref="RpcException.Trailers"/> on the thrown exception.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="statusCode">The gRPC status code to fault with.</param>
    /// <param name="detail">The status detail message. A null value is treated as an empty string.</param>
    /// <param name="trailers">The response trailers to attach. Must not be null.</param>
    /// <returns>A faulted <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="trailers"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> Faulted<TResponse>(StatusCode statusCode, string? detail, Metadata trailers)
    {
        ArgumentNullException.ThrowIfNull(trailers);
        return Faulted<TResponse>(new RpcException(new Status(statusCode, detail ?? string.Empty), trailers));
    }

    /// <summary>
    /// Builds a pending <see cref="AsyncUnaryCall{TResponse}"/> that answers with <paramref name="response"/> once
    /// <paramref name="gate"/> has completed: the fake for a server that answers when the test lets it, so the test can
    /// hold its caller at the call. Until then the call behaves as a real client's call that is waiting for its answer;
    /// once the gate has completed, as <see cref="Success{TResponse}(TResponse)"/>.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="gate">The task the answer waits for, such as the task of a <see cref="TaskCompletionSource"/>
    /// the test completes. Must not be null. An already completed gate answers at once.</param>
    /// <param name="response">The response the call completes with. Must not be null.</param>
    /// <param name="cancellationToken">The caller's token: canceled before the gate completes, it ends the call with
    /// <see cref="StatusCode.Cancelled"/>, as a real client does. Pass the token of the faked client method. A token that
    /// is already canceled ends the call at once, also when the gate has already completed, as a real client ends a call
    /// started with such a token.</param>
    /// <returns>A pending <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <remarks>
    /// <para>While the call waits, <c>GetStatus()</c> and <c>GetTrailers()</c> throw <see cref="InvalidOperationException"/>
    /// and the response headers have not arrived, as with a real client. When the gate completes, the call ends with the
    /// response, empty response headers, empty trailers (the same instance on every call) and <see cref="StatusCode.OK"/>.</para>
    /// <para>A gate that faults ends the call with the gate's exception, as <see cref="Faulted{TResponse}(Exception)"/>
    /// does: an <see cref="RpcException"/> gives its status and trailers, so completing the gate's
    /// <see cref="TaskCompletionSource"/> with an <see cref="RpcException"/> fails the call later. A canceled gate ends the
    /// call with a <see cref="TaskCanceledException"/> and <see cref="StatusCode.Cancelled"/>, as
    /// <see cref="Faulted{TResponse}(Exception)"/> does for an <see cref="OperationCanceledException"/>.</para>
    /// <para>The caller's token and disposal end a waiting call as a real client ends it: the response and headers tasks
    /// fail with an <see cref="RpcException"/> with <see cref="StatusCode.Cancelled"/> and the detail
    /// <c>Call canceled by the client.</c> or <c>gRPC call disposed.</c>, <c>GetStatus()</c> returns that status and
    /// <c>GetTrailers()</c> keeps throwing <see cref="InvalidOperationException"/>. The call ends once: after its end,
    /// neither the gate, the token nor disposal changes it, and the gate no longer keeps the call alive, so one gate
    /// can serve many calls.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="gate"/> or <paramref name="response"/> is null.</exception>
    public static AsyncUnaryCall<TResponse> SuccessAfter<TResponse>(Task gate, TResponse response, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(response);

        var pending = PendingUnaryCall<TResponse>.Start(cancellationToken);
        pending.AnswerAfter(gate, response);
        return pending.Call;
    }

    /// <summary>
    /// Builds a pending <see cref="AsyncUnaryCall{TResponse}"/> that the server never answers: it ends only when
    /// <paramref name="cancellationToken"/> is canceled, with <see cref="StatusCode.Cancelled"/>, as a real call does whose
    /// caller gives up or whose deadline token fires. The fake for a server that hangs.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="cancellationToken">The caller's token, the only thing that ends the call besides disposal. Pass the
    /// token of the faked client method. An already canceled token ends the call at once.</param>
    /// <returns>A pending <see cref="AsyncUnaryCall{TResponse}"/>.</returns>
    /// <remarks>
    /// While the call waits, <c>GetStatus()</c> and <c>GetTrailers()</c> throw <see cref="InvalidOperationException"/> and
    /// the response headers have not arrived, as with a real client. When the token is canceled, the response and headers
    /// tasks fail with an <see cref="RpcException"/> with <see cref="StatusCode.Cancelled"/> and the detail
    /// <c>Call canceled by the client.</c>, <c>GetStatus()</c> returns that status and <c>GetTrailers()</c> keeps throwing
    /// <see cref="InvalidOperationException"/>, as a real client reports a call its caller canceled. Disposing a waiting
    /// call ends it the same way, with the detail <c>gRPC call disposed.</c>. A token that cannot be canceled leaves the
    /// call waiting until it is disposed.
    /// </remarks>
    public static AsyncUnaryCall<TResponse> UntilCanceled<TResponse>(CancellationToken cancellationToken)
        => PendingUnaryCall<TResponse>.Start(cancellationToken).Call;

    /// <summary>
    /// Returns the status a call that fails with <paramref name="exception"/>, not an <see cref="RpcException"/>, reports:
    /// <see cref="StatusCode.Cancelled"/> for an <see cref="OperationCanceledException"/> (the status a real client reports
    /// for a canceled call) and <see cref="StatusCode.Unknown"/> (the status a gRPC server gives an unhandled exception)
    /// for every other type, with the exception message as detail.
    /// </summary>
    /// <param name="exception">The exception the call fails with.</param>
    /// <returns>The status.</returns>
    internal static Status StatusFor(Exception exception)
        => new(exception is OperationCanceledException ? StatusCode.Cancelled : StatusCode.Unknown, exception.Message);

    /// <summary>
    /// Builds a successful <see cref="AsyncServerStreamingCall{TResponse}"/> whose response stream
    /// yields <paramref name="responses"/> in order and then ends cleanly with a terminal
    /// <see cref="StatusCode.OK"/> status: the server-streaming shape a generated gRPC client
    /// returns on success.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="responses">The responses the stream yields, in order. Must not be null; an empty
    /// sequence produces a stream that ends immediately.</param>
    /// <returns>A successful <see cref="AsyncServerStreamingCall{TResponse}"/>.</returns>
    /// <remarks>
    /// The responses are materialized when the call is built, so a lazy sequence is enumerated once, at build time.
    /// The status and trailers accessors work immediately, and the trailers accessor returns the same
    /// <see cref="Metadata"/> instance on every call; a real client throws <see cref="InvalidOperationException"/> from
    /// them until the call completes.
    /// <c>MoveNext</c> with a canceled token returns a canceled task (awaiting it throws
    /// <see cref="OperationCanceledException"/>), where a real client by default surfaces an
    /// <see cref="RpcException"/> with <see cref="StatusCode.Cancelled"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="responses"/> is null.</exception>
    public static AsyncServerStreamingCall<TResponse> ServerStreaming<TResponse>(IEnumerable<TResponse> responses)
    {
        ArgumentNullException.ThrowIfNull(responses);
        return BuildServerStreaming(responses, fault: null);
    }

    /// <summary>
    /// Builds an <see cref="AsyncServerStreamingCall{TResponse}"/> whose response stream yields
    /// <paramref name="responses"/> in order and then throws an <see cref="RpcException"/> on the
    /// next read: the partial-stream-then-error shape that exercises a wrapper's mid-stream fault
    /// handling.
    /// </summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="statusCode">The gRPC status code the stream faults with after the responses.</param>
    /// <param name="responses">The responses yielded before the fault, in order. Must not be null; an
    /// empty sequence faults on the first read.</param>
    /// <param name="detail">The status detail message. A null value is treated as an empty string.</param>
    /// <returns>A faulted-after-<paramref name="responses"/> <see cref="AsyncServerStreamingCall{TResponse}"/>.</returns>
    /// <remarks>
    /// The responses are materialized when the call is built, so a lazy sequence is enumerated once, at build time.
    /// The status and trailers accessors work immediately and return the fault's status and trailers; the trailers
    /// accessor returns the same <see cref="Metadata"/> instance on every call. A real client throws
    /// <see cref="InvalidOperationException"/> from them until the call completes.
    /// <c>MoveNext</c> with a canceled token returns a canceled task (awaiting it throws
    /// <see cref="OperationCanceledException"/>), where a real client by default surfaces an
    /// <see cref="RpcException"/> with <see cref="StatusCode.Cancelled"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="responses"/> is null.</exception>
    public static AsyncServerStreamingCall<TResponse> ServerStreamingFaulted<TResponse>(
        StatusCode statusCode,
        IEnumerable<TResponse> responses,
        string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(responses);
        return BuildServerStreaming(responses, new RpcException(new Status(statusCode, detail ?? string.Empty)));
    }

    /// <summary>Constructs the server-streaming call from a materialized response list and an optional
    /// terminal fault, mirroring the five-parameter shape a real client exposes.</summary>
    /// <typeparam name="TResponse">The gRPC response message type.</typeparam>
    /// <param name="responses">The responses to yield.</param>
    /// <param name="fault">The exception to throw after the responses, or null to end cleanly.</param>
    /// <returns>The constructed call.</returns>
    private static AsyncServerStreamingCall<TResponse> BuildServerStreaming<TResponse>(IEnumerable<TResponse> responses, RpcException? fault)
    {
        // Always copy, even a list or array: a later change to the caller's collection must not reach the stream.
        IReadOnlyList<TResponse> items = responses.ToList();
        var reader = new FakeAsyncStreamReader<TResponse>(items, fault);
        Func<Status> getStatus = fault is not null
            ? () => fault.Status
            : static () => new Status(StatusCode.OK, string.Empty);
        var trailers = fault?.Trailers ?? new Metadata();
        Func<Metadata> getTrailers = () => trailers;

        return new AsyncServerStreamingCall<TResponse>(
            reader,
            Task.FromResult(new Metadata()),
            getStatus,
            getTrailers,
            static () => { });
    }
}
