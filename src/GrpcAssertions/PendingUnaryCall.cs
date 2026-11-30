using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;

namespace GrpcAssertions;

/// <summary>
/// The life cycle of a unary call that the server has not answered yet, as a real client reports it. Until the call ends,
/// <see cref="AsyncUnaryCall{TResponse}.GetStatus"/> and <see cref="AsyncUnaryCall{TResponse}.GetTrailers"/> throw
/// <see cref="InvalidOperationException"/> and the response headers have not arrived. The call ends once, by the first of
/// an answer, a fault, the caller's token or disposal; whatever comes later changes nothing.
/// </summary>
/// <typeparam name="TResponse">The gRPC response message type.</typeparam>
internal sealed class PendingUnaryCall<TResponse>
{
    /// <summary>The status detail a real client reports when the caller's token cancels the call.</summary>
    internal const string CanceledByClientDetail = "Call canceled by the client.";

    /// <summary>The status detail a real client reports when the call is disposed before it ends.</summary>
    internal const string DisposedDetail = "gRPC call disposed.";

    /// <summary>The message of the exception a real client throws from the status accessor while the call runs.</summary>
    internal const string StatusNotCompleteMessage = "Unable to get the status because the call is not complete.";

    /// <summary>The message of the exception a real client throws from the trailers accessor until the call has ended
    /// with an answer from the server.</summary>
    internal const string TrailersNotAvailableMessage = "Can't get the call trailers because the call has not completed successfully.";

    /// <summary>The response the call completes with, or the exception it fails with.</summary>
    private readonly TaskCompletionSource<TResponse> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The response headers, which arrive when the call ends.</summary>
    private readonly TaskCompletionSource<Metadata> _responseHeaders = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Guards <see cref="_status"/>, <see cref="_trailers"/> and <see cref="_registration"/>.</summary>
    private readonly Lock _sync = new();

    /// <summary>The final status; <see langword="null"/> while the call runs.</summary>
    private Status? _status;

    /// <summary>The trailers; <see langword="null"/> while the call runs and after the client ended it.</summary>
    private Metadata? _trailers;

    /// <summary>The registration on the caller's token.</summary>
    private CancellationTokenRegistration _registration;

    /// <summary>The response the gate answers with; the default once the call has ended.</summary>
    private TResponse? _answer;

    /// <summary>The gate's only path to this call, cut when the call ends, so that a gate that never completes keeps
    /// neither an ended call nor its response alive; <see langword="null"/> without a gate.</summary>
    private StrongBox<PendingUnaryCall<TResponse>?>? _gateLink;

    /// <summary>Initializes a new instance of the <see cref="PendingUnaryCall{TResponse}"/> class, with the call built
    /// over this life cycle. A fault of the response or headers task is marked observed when it happens, so a caller
    /// that never awaits it, such as one that gives up and disposes the call, raises no
    /// <see cref="TaskScheduler.UnobservedTaskException"/>.</summary>
    private PendingUnaryCall()
    {
        Call = new AsyncUnaryCall<TResponse>(_response.Task, _responseHeaders.Task, GetStatus, GetTrailers, DisposeCall);
        ObserveFault(_response.Task);
        ObserveFault(_responseHeaders.Task);
    }

    /// <summary>Gets the call, built over this life cycle.</summary>
    internal AsyncUnaryCall<TResponse> Call { get; }

    /// <summary>
    /// Starts a pending call that <paramref name="cancellationToken"/> ends with <see cref="StatusCode.Cancelled"/>. An
    /// already canceled token ends it at once, as a real client does for a call started with such a token.
    /// </summary>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The life cycle of the started call.</returns>
    internal static PendingUnaryCall<TResponse> Start(CancellationToken cancellationToken)
    {
        var pending = new PendingUnaryCall<TResponse>();
        var registration = cancellationToken.Register(() => pending.EndByClient(
            new Status(StatusCode.Cancelled, CanceledByClientDetail, new OperationCanceledException(cancellationToken))));

        bool ended;
        lock (pending._sync)
        {
            pending._registration = registration;
            ended = pending._status is not null;
        }

        if (ended)
        {
            registration.Unregister();
        }

        return pending;
    }

    /// <summary>
    /// Answers with <paramref name="response"/> once <paramref name="gate"/> has completed; a gate that faults ends the
    /// call as <see cref="Fail"/> does with the gate's first exception, and a canceled gate with a
    /// <see cref="TaskCanceledException"/> for the gate.
    /// </summary>
    /// <param name="gate">The task the answer waits for. An already completed gate is settled before this returns.</param>
    /// <param name="response">The answer.</param>
    /// <remarks>The gate reaches the call only through a link that the end of the call cuts, so a gate shared by many
    /// calls, or one that never completes, keeps none of the ended calls alive. A gate that faults after its call has
    /// ended still has its fault marked observed.</remarks>
    internal void AnswerAfter(Task gate, TResponse response)
    {
        var link = new StrongBox<PendingUnaryCall<TResponse>?>(this);
        lock (_sync)
        {
            if (_status is null)
            {
                _answer = response;
                _gateLink = link;
            }
            else
            {
                // An already canceled token ended the call in Start, before the link existed.
                link.Value = null;
            }
        }

        // The continuation captures the link, never this call.
        _ = gate.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                link.Value?.Settle(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Ends the call with the outcome of the completed <paramref name="gate"/>, unless it has ended.</summary>
    /// <param name="gate">The completed gate.</param>
    private void Settle(Task gate)
    {
        TResponse? response;
        lock (_sync)
        {
            response = _answer;
        }

        if (gate.IsCompletedSuccessfully)
        {
            Answer(response!);
        }
        else if (gate.Exception is { } faults)
        {
            Fail(faults.InnerExceptions[0]);
        }
        else
        {
            Fail(new TaskCanceledException(gate));
        }
    }

    /// <summary>Ends the call with <paramref name="response"/>, a <see cref="StatusCode.OK"/> status, and empty
    /// headers and trailers.</summary>
    /// <param name="response">The answer.</param>
    private void Answer(TResponse response)
    {
        if (TryEnd(new Status(StatusCode.OK, string.Empty), new Metadata()))
        {
            _ = _responseHeaders.TrySetResult(new Metadata());
            _ = _response.TrySetResult(response);
        }
    }

    /// <summary>
    /// Ends the call with <paramref name="exception"/>. An <see cref="RpcException"/> gives its status and trailers;
    /// any other exception gives the status <see cref="GrpcCallBuilder.StatusFor"/> derives and empty trailers.
    /// </summary>
    /// <param name="exception">The exception the response task fails with.</param>
    private void Fail(Exception exception)
    {
        var (status, trailers) = exception is RpcException rpcException
            ? (rpcException.Status, rpcException.Trailers)
            : (GrpcCallBuilder.StatusFor(exception), new Metadata());
        if (TryEnd(status, trailers))
        {
            _ = _responseHeaders.TrySetResult(new Metadata());
            _ = _response.TrySetException(exception);
        }
    }

    /// <summary>Ends the call from the client side with <paramref name="status"/>: no headers and no trailers arrive,
    /// and the response and headers tasks fail with an <see cref="RpcException"/> that carries the status.</summary>
    /// <param name="status">The status the client ends the call with.</param>
    private void EndByClient(Status status)
    {
        if (TryEnd(status, trailers: null))
        {
            var exception = new RpcException(status);
            _ = _responseHeaders.TrySetException(exception);
            _ = _response.TrySetException(exception);
        }
    }

    /// <summary>Marks the fault of <paramref name="task"/> as observed when it faults, so that it does not raise
    /// <see cref="TaskScheduler.UnobservedTaskException"/>.</summary>
    /// <param name="task">The task whose fault nobody has to await.</param>
    private static void ObserveFault(Task task)
        => _ = task.ContinueWith(
            static faulted => _ = faulted.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    /// <summary>Records the end of the call when it has not ended yet, stops listening to the caller's token, and cuts the
    /// gate's link to the call.</summary>
    /// <param name="status">The final status.</param>
    /// <param name="trailers">The trailers, or <see langword="null"/> when the client ended the call.</param>
    /// <returns><see langword="true"/> when this ended the call; <see langword="false"/> when it had ended before.</returns>
    private bool TryEnd(Status status, Metadata? trailers)
    {
        CancellationTokenRegistration registration;
        lock (_sync)
        {
            if (_status is not null)
            {
                return false;
            }

            _status = status;
            _trailers = trailers;
            registration = _registration;
            _answer = default;
            _gateLink?.Value = null;
        }

        registration.Unregister();
        return true;
    }

    /// <summary>Returns the final status, as the call's status accessor.</summary>
    /// <returns>The final status.</returns>
    /// <exception cref="InvalidOperationException">The call has not ended.</exception>
    private Status GetStatus()
    {
        lock (_sync)
        {
            return _status ?? throw new InvalidOperationException(StatusNotCompleteMessage);
        }
    }

    /// <summary>Returns the trailers, as the call's trailers accessor: the same instance on every call.</summary>
    /// <returns>The trailers.</returns>
    /// <exception cref="InvalidOperationException">The call has not ended, or the client ended it.</exception>
    private Metadata GetTrailers()
    {
        lock (_sync)
        {
            return _trailers ?? throw new InvalidOperationException(TrailersNotAvailableMessage);
        }
    }

    /// <summary>Disposes the call: a call that has not ended ends with <see cref="StatusCode.Cancelled"/>, as a real
    /// client's does; an ended call does not change.</summary>
    private void DisposeCall() => EndByClient(new Status(StatusCode.Cancelled, DisposedDetail));
}
