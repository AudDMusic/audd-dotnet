#if !NET8_0_OR_GREATER
using System.Net.Sockets;
using System.Security.Authentication;
#endif

namespace AudD.Internal;

/// <summary>
/// Determines which conditions are retryable for a given endpoint.
/// </summary>
internal enum RetryClass
{
    /// <summary>Idempotent reads (streams.list, getCallbackUrl, stored plays, airplay reports): retry on 408/429/5xx + any connection error.</summary>
    Read,

    /// <summary>recognize/recognize_enterprise/find_lyrics: retry on pre-upload connection failures + 5xx.
    /// Do NOT retry on read-timeout-after-upload (cost protection).</summary>
    Recognition,

    /// <summary>addStream/setUrl/deleteStream/setCallbackUrl/upload: retry only on pre-upload connection failures.
    /// Do NOT retry on 5xx (the side effect may have happened).</summary>
    Mutating,
}

internal sealed record RetryPolicy(
    RetryClass RetryClass,
    int MaxAttempts = 3,
    double BackoffFactor = 0.5,
    double BackoffMaxSeconds = 30.0);

internal static class RetryClassifier
{
    private const int HttpRequestTimeout = 408;
    private const int HttpTooManyRequests = 429;
    private const int HttpServerErrorFloor = 500;

    public static bool ShouldRetryStatus(int httpStatus, RetryClass cls) => cls switch
    {
        RetryClass.Read => httpStatus is HttpRequestTimeout or HttpTooManyRequests
                          || httpStatus >= HttpServerErrorFloor,
        RetryClass.Recognition => httpStatus >= HttpServerErrorFloor,
        RetryClass.Mutating => false,
        _ => false,
    };

    public static bool ShouldRetryException(Exception exc, RetryClass cls) => cls switch
    {
        RetryClass.Read => IsTransportException(exc),
        RetryClass.Recognition => FailedToConnect(exc),
        RetryClass.Mutating => FailedToConnect(exc),
        _ => false,
    };

    /// <summary>
    /// Whether no connection could be made (DNS, TCP, TLS), so nothing of the request was
    /// sent. An HttpRequestException alone doesn't say so: a connection that breaks after
    /// the upload, when the server may already have the request, gives one as well.
    /// </summary>
    public static bool FailedToConnect(Exception exc)
    {
        if (exc is not HttpRequestException http) return false;
#if NET8_0_OR_GREATER
        return http.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError
            or HttpRequestError.ProxyTunnelError;
#else
        // A failure on a connection that was made has an IOException here, with the
        // SocketException inside it. (So has a TLS handshake that was cut off: not retried.)
        return http.InnerException is SocketException or AuthenticationException;
#endif
    }

    public static bool IsTransportException(Exception exc)
    {
        if (exc is HttpRequestException) return true;
        if (exc is TaskCanceledException) return true; // typically read-timeout
        return false;
    }
}
