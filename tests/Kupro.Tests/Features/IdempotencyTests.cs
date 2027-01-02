using System.Net;
using System.Security.Claims;
using System.Text;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Data;
using Kupro.Api.Features.Users;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>A retry with the same key after the first answer was lost (task 094): what a proxy's timeout leaves behind.</summary>
public sealed class IdempotencyTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private HttpContext? _last;

    [Fact]
    public async Task A_caller_who_hangs_up_gets_the_whole_answer_on_a_retry()
    {
        var me = await UserIdAsync();
        using var hangUp = new CancellationTokenSource();
        var runs = 0;
        // As MVC writes a result: nothing more once the request is aborted.
        async Task Endpoint(HttpContext context)
        {
            runs++;
            await hangUp.CancelAsync();
            if (!context.RequestAborted.IsCancellationRequested)
            {
                await context.Response.WriteAsync("the answer", Ct);
            }
        }

        // No one is left to send the answer to. The request still counts as aborted, so it isn't logged as a server error.
        await Should.ThrowAsync<OperationCanceledException>(() => SendAsync(me, Endpoint, hangUp.Token));
        _last!.RequestAborted.IsCancellationRequested.ShouldBeTrue();

        (await SendAsync(me, Endpoint, Ct)).ShouldBe((HttpStatusCode.OK, "the answer"));
        runs.ShouldBe(1);
    }

    [Fact]
    public async Task A_request_that_fails_can_be_retried_at_once()
    {
        var me = await UserIdAsync();
        await Should.ThrowAsync<InvalidOperationException>(() => SendAsync(me, _ => throw new InvalidOperationException("boom"), Ct));

        (await SendAsync(me, context => context.Response.WriteAsync("done", Ct), Ct)).ShouldBe((HttpStatusCode.OK, "done"));
    }

    private async Task<Guid> UserIdAsync()
    {
        var (client, _, _) = await NewWorkspaceAsync();
        return (await GetAsync<MeResponse>(client, "/api/v1/me")).Id;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(Guid user, RequestDelegate endpoint, CancellationToken aborted)
    {
        using var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            User = new(new ClaimsIdentity([new Claim(KuproClaims.UserId, user.ToString())], "test")),
            RequestAborted = aborted,
            RequestServices = Factory.Services,
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/thing";
        context.Request.Headers[IdempotencyMiddleware.Header] = "once";
        context.Response.Body = body;
        _last = context;
        await new IdempotencyMiddleware(endpoint, TimeProvider.System)
            .InvokeAsync(context, Factory.Services.GetRequiredService<IDbContextFactory<KuproDbContext>>());
        return ((HttpStatusCode)context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
    }
}
