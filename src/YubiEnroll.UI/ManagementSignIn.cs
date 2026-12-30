using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.Identity.Client;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

// The interactive flow exists only at Connect. Each operation acquires a token silently for that same account.
internal static class ManagementSignIn
{
    // Match YubiEnroll 1.2.0's delegated Graph permissions. MSAL adds the
    // reserved offline_access/openid/profile scopes itself.
    private static readonly string[] Scopes =
        ["https://graph.microsoft.com/UserAuthenticationMethod.ReadWrite.All",
         "https://graph.microsoft.com/User.ReadBasic.All"];
    private static readonly HttpClient Graph = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    // Only MSAL serves this static, local response. Never inject account or token data.
    internal const string SignInSuccessHtml = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <title>Sign-in complete | Passkey Desk SDK Preview</title>
        <style>
          body { background:#f3f6f7; color:#183240; font-family:Segoe UI,system-ui,sans-serif; margin:0; }
          main { max-width:520px; padding:46px; margin:9vh auto; background:white; border-radius:16px; box-shadow:0 8px 36px #19324418; }
          .brand { display:flex; align-items:center; gap:12px; margin-bottom:35px; font-size:19px; font-weight:650; color:#146574; }
          .mark { width:40px; height:40px; border-radius:12px; background:#176f7e; display:grid; place-items:center; color:white; font-size:24px; }
          .check { display:grid; place-items:center; background:#e6f4eb; color:#217342; border-radius:50%; width:58px; height:58px; font-size:31px; font-weight:bold; }
          h1 { font-size:26px; font-weight:650; margin:22px 0 8px; }
          p { line-height:1.65; color:#425764; }
          .warning { border-top:1px solid #e4e9ec; margin-top:26px; padding-top:18px; font-size:13px; }
        </style></head>
        <body><main>
          <div class="brand"><div class="mark" aria-hidden="true">&#9670;</div>Passkey Desk <small>SDK Preview</small></div>
          <div class="check" aria-hidden="true">&#10003;</div><h1>Sign-in complete</h1>
          <p>Microsoft Entra sign-in has finished. Return to Passkey Desk SDK Preview to continue your work. You can close this browser tab.</p>
          <p class="warning">For your security, do not share this page or the browser address bar.</p>
        </main></body></html>
        """;

    internal const string SignInErrorHtml = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <title>Sign-in not completed | Passkey Desk SDK Preview</title>
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
        <style>body{font-family:Segoe UI,system-ui,sans-serif;background:#f3f6f7;color:#183240;padding:60px 20px}
        main{background:white;border-radius:14px;max-width:520px;margin:auto;padding:35px}p{line-height:1.6}</style></head>
        <body><main><h1>Sign-in not completed</h1>
        <p>Return to Passkey Desk SDK Preview and check the sign-in result. You can close this browser tab.</p>
        <p>For your security, do not share this page or the browser address bar.</p>
        </main></body></html>
        """;

    internal sealed record EnrollmentConnection(ManagementGraph Directory, NativeEnrollmentGraph Registration);

    internal static async Task<ManagementGraph> ConnectAsync(TenantSetup tenant, CancellationToken cancellation) =>
        (await ConnectEnrollmentAsync(tenant, cancellation)).Directory;

    internal static async Task<EnrollmentConnection> ConnectEnrollmentAsync(TenantSetup tenant, CancellationToken cancellation)
    {
        var tenantId = Guid.Parse(tenant.TenantId);
        var client = PublicClientApplicationBuilder.Create(tenant.ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{tenantId:D}")
            .WithRedirectUri(LoopbackAddress(tenant.RedirectUri).AbsoluteUri).Build();
        var login = await client.AcquireTokenInteractive(Scopes)
            .WithPrompt(Prompt.SelectAccount)
            .WithUseEmbeddedWebView(false)
            .WithSystemWebViewOptions(new SystemWebViewOptions
            {
                HtmlMessageSuccess = SignInSuccessHtml,
                HtmlMessageError = SignInErrorHtml
            }).ExecuteAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        VerifyTenant(login);
        var account = login.Account ?? throw new InvalidOperationException("The sign-in did not return an administrator account.");

        async Task<string> SilentToken(CancellationToken ct)
        {
            var token = await client.AcquireTokenSilent(Scopes, account).ExecuteAsync(ct);
            VerifyTenant(token);
            if (token.Account?.HomeAccountId.Identifier != account.HomeAccountId.Identifier)
                throw new InvalidOperationException("The signed-in account changed. Connect again.");
            return token.AccessToken;
        }

        return new(new ManagementGraph(Graph, SilentToken), new NativeEnrollmentGraph(Graph, tenantId, SilentToken));

        void VerifyTenant(AuthenticationResult token)
        {
            if (!Guid.TryParse(token.TenantId, out var actual) || actual != tenantId)
                throw new InvalidOperationException("The signed-in tenant does not match the selected tenant.");
        }
    }

    // MSAL selects a new port for bare localhost and would discard the configured path.
    internal static Uri LoopbackAddress(string configured)
    {
        var uri = new Uri(configured);
        if (uri.Scheme != "http" || uri.Host != "localhost" || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0) throw new InvalidOperationException("Invalid sign-in callback.");
        if (!uri.IsDefaultPort) return uri;
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return new UriBuilder(uri) { Port = ((IPEndPoint)probe.LocalEndpoint).Port }.Uri;
    }

}
