using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Tests.Fakes;

namespace GesDelta.Tests;

public class FakeLlmClientTests
{
    private static LlmRequest CreateRequest(
        string user = "Analyze this material") =>
        new(
            System: "Return JSON",
            User: user,
            JsonSchema: null,
            Profile: new LlmProfile(
                Temperature: 0.2,
                MaxOutputTokens: 2000,
                CallTimeoutSec: 120));

    private static LlmResult CreateSuccess(
        string text = "{\"ok\":true}") =>
        new(
            Ok: true,
            Text: text,
            Reason: null,
            TokensUsed: 350,
            ModelUsed: "test-model");

    private static LlmResult CreateFailure(
        string reason = "rate_limit") =>
        new(
            Ok: false,
            Text: null,
            Reason: reason,
            TokensUsed: 0,
            ModelUsed: "test-model");

    [Test]
    public async Task CompleteAsync_ReturnsConfiguredResponse()
    {
        var expected = CreateSuccess();
        ILlmClient client = new FakeLlmClient(expected);

        var actual = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(actual, Is.SameAs(expected));
    }

    [Test]
    public async Task CompleteAsync_ReturnsResponsesInOrder()
    {
        var first = CreateFailure("rate_limit");
        var second = CreateFailure("length");
        var third = CreateSuccess();

        var client = new FakeLlmClient(
            first,
            second,
            third);

        var request = CreateRequest();

        var actualFirst = await client.CompleteAsync(
            request,
            CancellationToken.None);

        var actualSecond = await client.CompleteAsync(
            request,
            CancellationToken.None);

        var actualThird = await client.CompleteAsync(
            request,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(actualFirst, Is.SameAs(first));
            Assert.That(actualSecond, Is.SameAs(second));
            Assert.That(actualThird, Is.SameAs(third));
            Assert.That(client.CallCount, Is.EqualTo(3));
            Assert.That(client.RemainingResponses, Is.Zero);
        });
    }

    [Test]
    public async Task CompleteAsync_RecordsRequestsInOrder()
    {
        var client = new FakeLlmClient(
            CreateSuccess(),
            CreateSuccess());

        var first = CreateRequest("First material");
        var second = CreateRequest("Second material");

        await client.CompleteAsync(
            first,
            CancellationToken.None);

        await client.CompleteAsync(
            second,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(client.CallCount, Is.EqualTo(2));

            Assert.That(
                client.Requests,
                Is.EqualTo(new[] { first, second }));
        });
    }

    [Test]
    public void NewClient_HasNoCalls()
    {
        var client = new FakeLlmClient(
            CreateSuccess());

        Assert.Multiple(() =>
        {
            Assert.That(client.CallCount, Is.Zero);
            Assert.That(client.Requests, Is.Empty);
            Assert.That(
                client.RemainingResponses,
                Is.EqualTo(1));
        });
    }

    [Test]
    public void CompleteAsync_WithoutConfiguredResponse_Throws()
    {
        var client = new FakeLlmClient();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await client.CompleteAsync(
                CreateRequest(),
                CancellationToken.None));

        Assert.That(client.CallCount, Is.EqualTo(1));
    }

    [Test]
    public void CompleteAsync_WhenCancelled_DoesNotConsumeResponse()
    {
        var client = new FakeLlmClient(
            CreateSuccess());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await client.CompleteAsync(
                CreateRequest(),
                cts.Token));

        Assert.Multiple(() =>
        {
            Assert.That(client.CallCount, Is.Zero);
            Assert.That(client.Requests, Is.Empty);
            Assert.That(
                client.RemainingResponses,
                Is.EqualTo(1));
        });
    }

    [TestCase("rate_limit")]
    [TestCase("network")]
    [TestCase("server")]
    [TestCase("timeout")]
    [TestCase("length")]
    [TestCase("empty")]
    [TestCase("all_models_unavailable")]
    public async Task CompleteAsync_ReturnsFailureAsValue(
        string reason)
    {
        var expected = CreateFailure(reason);
        var client = new FakeLlmClient(expected);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Text, Is.Null);
            Assert.That(result.Reason, Is.EqualTo(reason));
            Assert.That(result.TokensUsed, Is.Zero);
            Assert.That(result.ModelUsed, Is.EqualTo("test-model"));
        });
    }
}
