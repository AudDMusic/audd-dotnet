using AudD.Internal;
using Xunit;

namespace AudD.Tests.Unit;

public class RetryPolicyTests
{
    [Fact]
    public void Read_RetriesOn500Series()
    {
        Assert.True(RetryClassifier.ShouldRetryStatus(500, RetryClass.Read));
        Assert.True(RetryClassifier.ShouldRetryStatus(502, RetryClass.Read));
        Assert.True(RetryClassifier.ShouldRetryStatus(503, RetryClass.Read));
        Assert.True(RetryClassifier.ShouldRetryStatus(429, RetryClass.Read));
        Assert.True(RetryClassifier.ShouldRetryStatus(408, RetryClass.Read));
        Assert.False(RetryClassifier.ShouldRetryStatus(200, RetryClass.Read));
        Assert.False(RetryClassifier.ShouldRetryStatus(404, RetryClass.Read));
    }

    [Fact]
    public void Recognition_RetriesOn5xxOnly()
    {
        Assert.True(RetryClassifier.ShouldRetryStatus(500, RetryClass.Recognition));
        Assert.False(RetryClassifier.ShouldRetryStatus(429, RetryClass.Recognition));
        Assert.False(RetryClassifier.ShouldRetryStatus(408, RetryClass.Recognition));
        Assert.False(RetryClassifier.ShouldRetryStatus(200, RetryClass.Recognition));
    }

    [Fact]
    public void Mutating_NeverRetriesOnStatus()
    {
        Assert.False(RetryClassifier.ShouldRetryStatus(500, RetryClass.Mutating));
        Assert.False(RetryClassifier.ShouldRetryStatus(429, RetryClass.Mutating));
        Assert.False(RetryClassifier.ShouldRetryStatus(200, RetryClass.Mutating));
    }

    [Fact]
    public void Read_RetriesOnTransportException()
    {
        Assert.True(RetryClassifier.ShouldRetryException(new HttpRequestException("net"), RetryClass.Read));
        Assert.True(RetryClassifier.ShouldRetryException(new TaskCanceledException(), RetryClass.Read));
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    public void RecognitionAndMutating_RetryWhenNoConnectionCouldBeMade(HttpRequestError error)
    {
        var exc = new HttpRequestException(error);
        Assert.True(RetryClassifier.ShouldRetryException(exc, RetryClass.Recognition));
        Assert.True(RetryClassifier.ShouldRetryException(exc, RetryClass.Mutating));
    }

    [Theory]
    [InlineData(HttpRequestError.ResponseEnded)]
    [InlineData(HttpRequestError.Unknown)]
    [InlineData(null)] // from a handler that doesn't say
    public void RecognitionAndMutating_DoNotRetryWhenTheServerMayHaveTheRequest(HttpRequestError? error)
    {
        var exc = error is { } e ? new HttpRequestException(e) : new HttpRequestException("net");
        Assert.False(RetryClassifier.ShouldRetryException(exc, RetryClass.Recognition));
        Assert.False(RetryClassifier.ShouldRetryException(exc, RetryClass.Mutating));
    }

    [Fact]
    public void RecognitionAndMutating_DoNotRetryATimeout()
    {
        Assert.False(RetryClassifier.ShouldRetryException(new TaskCanceledException(), RetryClass.Recognition));
        Assert.False(RetryClassifier.ShouldRetryException(new TaskCanceledException(), RetryClass.Mutating));
    }
}
