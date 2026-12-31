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
    // Static, self-contained MSAL browser completion pages. The SVG is the same
    // Passkey Desk mark as Assets/App.svg; no scripts, external resources or user data.
    internal const string SignInSuccessHtml = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; object-src 'none'">
        <title>Sign-in complete | Passkey Desk SDK Preview</title>
        <style>
          body { background:#f3f6f7; color:#183240; font-family:Segoe UI,system-ui,sans-serif; margin:0; min-height:100vh;
                 box-sizing:border-box; padding:24px; display:grid; place-items:center; }
          main { box-sizing:border-box; width:100%; max-width:560px; padding:35px 39px 27px; margin:0;
                 background:white; border:1px solid #e1e7e9; border-radius:14px; box-shadow:0 12px 32px #223a4211; }
          .brand { display:flex; align-items:center; gap:12px; color:#0B536F; border-bottom:1px solid #e4e9eb;
                   padding-bottom:24px; margin-bottom:26px; }
          .logo { width:46px; height:46px; flex:none; }
          .brand-name { display:block; font-size:19px; font-weight:650; }
          .brand-subtitle { display:block; color:#52606B; font-size:12px; margin-top:1px; }
          .result { display:flex; align-items:center; gap:14px; }
          .status { width:48px; height:48px; border-radius:50%; display:grid; place-items:center; flex:none;
                    font-size:26px; font-weight:650; }
          .success { background:#eaf4d6; color:#386314; }
          .error { background:#fff1e8; color:#9b4b25; }
          h1 { font-size:25px; line-height:1.25; color:#0B536F; font-weight:650; margin:0; }
          p { font-size:15px; line-height:1.6; margin:0; color:#52606B; }
          .details { margin-top:18px; }
          .notice { margin-top:23px; padding-top:16px; border-top:1px solid #e4e9eb; font-size:12px; }
          @media (max-width:560px) { main { padding:27px 24px; } h1 { font-size:22px; } }
        </style></head>
        <body><main>
          <div class="brand">
            <svg class="logo" viewBox="0 0 64 64" aria-hidden="true" focusable="false">
              <g fill-rule="evenodd">
                <path fill="#41898E" d="M12 3 H39 Q48 3 48 12 V16 H27 Q16 16 16 27 V47 H12 Q3 47 3 38 V12 Q3 3 12 3 Z"/>
                <path fill="#0B536F" d="M28 18 H52 Q61 18 61 27 V52 Q61 61 52 61 H28 Q18 61 18 52 V28 Q18 18 28 18 Z"/>
                <path fill="#A4D52A" d="M40 27 C44.4 27 48 30.6 48 35 C48 38.1 46.3 40.7 43.8 42 L46.1 50.2 Q46.4 51.5 45 51.5 H35 Q33.6 51.5 33.9 50.2 L36.2 42 C33.7 40.7 32 38.1 32 35 C32 30.6 35.6 27 40 27 Z"/>
              </g>
            </svg>
            <div><span class="brand-name">Passkey Desk</span><span class="brand-subtitle">for YubiKeys · SDK Preview</span></div>
          </div>
          <div class="result"><div class="status success" aria-hidden="true">&#10003;</div>
            <h1>Sign-in complete</h1></div>
          <p class="details">Microsoft Entra sign-in has finished. Return to Passkey Desk to continue your work. You can close this browser tab.</p>
          <p class="notice">For your security, do not share this page or the browser address bar.</p>
        </main></body></html>
        """;

    internal const string SignInErrorHtml = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; object-src 'none'">
        <title>Sign-in not completed | Passkey Desk SDK Preview</title>
        <style>
          body { background:#f3f6f7; color:#183240; font-family:Segoe UI,system-ui,sans-serif; margin:0; min-height:100vh;
                 box-sizing:border-box; padding:24px; display:grid; place-items:center; }
          main { box-sizing:border-box; width:100%; max-width:560px; padding:35px 39px 27px; margin:0;
                 background:white; border:1px solid #e1e7e9; border-radius:14px; box-shadow:0 12px 32px #223a4211; }
          .brand { display:flex; align-items:center; gap:12px; color:#0B536F; border-bottom:1px solid #e4e9eb;
                   padding-bottom:24px; margin-bottom:26px; }
          .logo { width:46px; height:46px; flex:none; }
          .brand-name { display:block; font-size:19px; font-weight:650; }
          .brand-subtitle { display:block; color:#52606B; font-size:12px; margin-top:1px; }
          .result { display:flex; align-items:center; gap:14px; }
          .status { width:48px; height:48px; border-radius:50%; display:grid; place-items:center; flex:none;
                    font-size:26px; font-weight:650; }
          .success { background:#eaf4d6; color:#386314; }
          .error { background:#fff1e8; color:#9b4b25; }
          h1 { font-size:25px; line-height:1.25; color:#0B536F; font-weight:650; margin:0; }
          p { font-size:15px; line-height:1.6; margin:0; color:#52606B; }
          .details { margin-top:18px; }
          .notice { margin-top:23px; padding-top:16px; border-top:1px solid #e4e9eb; font-size:12px; }
          @media (max-width:560px) { main { padding:27px 24px; } h1 { font-size:22px; } }
        </style></head>
        <body><main>
          <div class="brand">
            <svg class="logo" viewBox="0 0 64 64" aria-hidden="true" focusable="false">
              <g fill-rule="evenodd">
                <path fill="#41898E" d="M12 3 H39 Q48 3 48 12 V16 H27 Q16 16 16 27 V47 H12 Q3 47 3 38 V12 Q3 3 12 3 Z"/>
                <path fill="#0B536F" d="M28 18 H52 Q61 18 61 27 V52 Q61 61 52 61 H28 Q18 61 18 52 V28 Q18 18 28 18 Z"/>
                <path fill="#A4D52A" d="M40 27 C44.4 27 48 30.6 48 35 C48 38.1 46.3 40.7 43.8 42 L46.1 50.2 Q46.4 51.5 45 51.5 H35 Q33.6 51.5 33.9 50.2 L36.2 42 C33.7 40.7 32 38.1 32 35 C32 30.6 35.6 27 40 27 Z"/>
              </g>
            </svg>
            <div><span class="brand-name">Passkey Desk</span><span class="brand-subtitle">for YubiKeys · SDK Preview</span></div>
          </div>
          <div class="result"><div class="status error" aria-hidden="true">!</div>
            <h1>Sign-in not completed</h1></div>
          <p class="details">The Microsoft Entra sign-in could not be completed. Return to Passkey Desk and check the sign-in result. You can close this browser tab.</p>
          <p class="notice">For your security, do not share this page or the browser address bar.</p>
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
