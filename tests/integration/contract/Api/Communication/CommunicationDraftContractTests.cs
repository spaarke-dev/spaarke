using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Moq;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// Ontology task 189 (#3806, uac-r2 review 2026-12-06): <c>POST /api/communications/draft</c> drafts over the text the
/// caller sends and nothing else. It has no grounding, so it reads NO Dataverse data: not as the caller, not app-only,
/// not on the caller's behalf, and it does not even resolve the caller. Any future grounding goes through the reviewed
/// 191h seam with an access review; this test fails the day a read appears on this route.
/// </summary>
[Trait("Category", "Security")]
public class CommunicationDraftContractTests : IClassFixture<CommunicationTemplateListHost>
{
    private readonly CommunicationTemplateListHost _host;

    public CommunicationDraftContractTests(CommunicationTemplateListHost host)
    {
        _host = host;
        _host.Reset();
    }

    [Fact]
    public async Task Draft_AuthenticatedCaller_ReturnsTheDraft_AndMakesZeroDataverseReads()
    {
        using var client = _host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/communications/draft")
        {
            Content = JsonContent.Create(new
            {
                intent = "concise",
                currentBody = "Thanks for the update, I will look at the draft and get back to you by Friday at the latest.",
                isHtml = false,
                subject = "Re: draft agreement",
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token-189");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("text").GetString().Should().NotBeNullOrWhiteSpace();
        _host.DraftAi.Requests.Should().ContainSingle().Which.Intent.Should().Be("concise");

        // Zero Dataverse reads: no impersonated query, no caller resolution (a systemuser read), and no app-only,
        // delegated or write client (all STRICT mocks with no setups).
        _host.Query.Calls.Should().BeEmpty();
        _host.Identity.Verify(
            i => i.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.Identity.VerifyNoOtherCalls();
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }
}
