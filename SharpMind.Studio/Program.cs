using Microsoft.AspNetCore.HttpOverrides;
using SharpMind.Studio;
using SharpMind.Studio.Components;
using SharpMind.Studio.Registry;
using SharpMind.Studio.Services;
using SharpMind.Studio.Services.Chat;
using SharpMind.Studio.Services.Company;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Sharing;
using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.A2ui;
using SharpMind.Studio.Core.Gateway;
using SharpMind.Studio.Core.HuggingFace;
using SharpMind.Studio.Core.OpenRouter;
using SharpMind.Studio.Services.HostedInference;
using Yarp.ReverseProxy.Forwarder;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["Studio:Root"] is { Length: > 0 } root)
    StudioPaths.UseRoot(root);

builder.WebHost.UseStaticWebAssets();

var studioUrls = builder.Configuration["Studio:Url"] ?? "http://127.0.0.1:5117";
// The LAN port is always bound. GatewayAuthMiddleware answers other addresses with 404
// until LAN pairing is on, so the Settings toggle takes effect without a restart.
studioUrls += ";" + (builder.Configuration["Studio:LanUrl"] ?? "http://0.0.0.0:5118");
builder.WebHost.UseUrls(studioUrls);
builder.Services.Configure<StudioOptions>(builder.Configuration.GetSection("Studio"));
builder.Services.AddScoped<StudioWorkspaceService>();
builder.Services.AddSingleton(new ShareStore(StudioPaths.Projects));
builder.Services.AddSingleton(new GuestToolPolicyStore(StudioPaths.Projects));
builder.Services.AddSingleton<StudioPluginService>();
builder.Services.AddSingleton<ThemeService>();
builder.Services.AddSingleton<StudioActivityService>();
builder.Services.AddSingleton<StudioCanaryService>();
builder.Services.AddSingleton<ModelCatalogService>();
builder.Services.AddSingleton<InferenceSettingsService>();
builder.Services.AddSingleton<OpenRouterSettingsService>();
builder.Services.AddSingleton<SharpMind.Studio.Services.StudioSafetyService>();
builder.Services.AddScoped<OpenRouterChatBackend>();
builder.Services.AddSingleton<ComputeProviderService>();
builder.Services.AddSingleton<ComputeChatBackend>();
builder.Services.AddSingleton<DockerHostService>();
builder.Services.AddSingleton<RunpodService>();
builder.Services.AddSingleton<VultrService>();
builder.Services.AddSingleton<AkamaiService>();
builder.Services.AddSingleton<ComputeDashboardService>();
builder.Services.AddSingleton<ComputeActivityService>();
builder.Services.AddSingleton<ComputeIdleService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ComputeIdleService>());
builder.Services.AddSingleton(SshKnownHosts.Default);
builder.Services.AddSingleton<SshHostService>();

// Account service. Tokens are in memory for now; the OS keystore comes with the pairing work.
builder.Services.AddSingleton(new RegistryOptions
{
    BaseUrl = builder.Configuration["Studio:RegistryUrl"] ?? "https://app.integral2u.com",
});
builder.Services.AddSingleton<ITokenStore, DpapiTokenStore>();
builder.Services.AddSingleton(sp => new RegistryClient(
    new HttpClient(),
    sp.GetRequiredService<RegistryOptions>(),
    sp.GetRequiredService<ITokenStore>()));
builder.Services.AddSingleton<RegistrySession>();
builder.Services.Configure<HostedInferenceOptions>(
    builder.Configuration.GetSection("Studio:HostedInference"));
builder.Services.AddHttpClient(HostedInferenceService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<HostedInferenceService>();
builder.Services.AddHostedService<HostedInferenceRefreshService>();
builder.Services.AddSingleton<InstanceKeyStore>();
builder.Services.AddSingleton<InstancePresenceService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InstancePresenceService>());
builder.Services.AddSingleton<InstanceTunnelService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InstanceTunnelService>());

// Tunnel requests arrive from loopback; forwarded headers restore the phone's address, host and
// scheme. Only loopback counts as a trusted proxy, so a LAN client cannot spoof them.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedHost |
        ForwardedHeaders.XForwardedProto;
});
builder.Services.AddHttpClient<OpenRouterClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddHttpClient<ComputeClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddHttpClient<RunpodClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddHttpClient<VultrClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddHttpClient<AkamaiClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddHttpClient<HuggingFaceClient>(client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddSingleton<SharpMind.Studio.Core.Chat.StudioModelHost>();
builder.Services.AddSingleton<MarkdownService>();
builder.Services.AddSingleton<SystemWorkSkillsService>();
builder.Services.AddScoped<StudioAgentService>();
builder.Services.AddScoped<StudioAgentRunner>();
builder.Services.AddScoped<SharpMind.Studio.Services.Company.CompanyAgentInvoker>();
builder.Services.AddScoped<SharpMind.Studio.Services.Company.ICompanyAgentInvoker>(services =>
    services.GetRequiredService<SharpMind.Studio.Services.Company.CompanyAgentInvoker>());
builder.Services.AddSingleton<SharpMind.Studio.Services.Company.CompanyRunService>();
builder.Services.AddSingleton<SharpMind.Studio.Services.Company.CompanyEntitlementService>();
builder.Services.AddScoped<SharpMind.Studio.Services.WorkChatEntitlementService>();
builder.Services.AddSingleton<SharpMind.Studio.Services.Company.CompanyRepositoryService>();
builder.Services.AddSingleton<SharpMind.Studio.Services.Company.ICompanyRepositoryPublisher>(services =>
    services.GetRequiredService<SharpMind.Studio.Services.Company.CompanyRepositoryService>());
builder.Services.AddSingleton<GatewayService>();
builder.Services.AddSingleton<GatewayRateLimiter>();
builder.Services.AddHttpForwarder();
builder.Services.AddSingleton(new HttpMessageInvoker(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    AutomaticDecompression = System.Net.DecompressionMethods.None,
    UseCookies = false,
    UseProxy = false,
    ConnectTimeout = TimeSpan.FromSeconds(10),
}));
builder.Services.AddSingleton<WorkToolService>();
builder.Services.AddSingleton<EmbeddedPluginHost>();
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Vault.VaultStore(
        SharpMind.Studio.Core.Storage.StudioPaths.VaultFile,
        SharpMind.Studio.Core.Storage.StudioPaths.VaultKeyFile));
builder.Services.AddSingleton<SharpMind.Studio.Core.Vault.ISecretResolver>(services =>
    services.GetRequiredService<SharpMind.Studio.Core.Vault.VaultStore>());
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Vault.ToolSecretGrantStore(
        SharpMind.Studio.Core.Storage.StudioPaths.ToolSecretsFile));
builder.Services.AddScoped<VaultUsageService>();
builder.Services.AddSingleton<McpRuntimeCheckService>();
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Mcp.McpOAuthStore(
        SharpMind.Studio.Core.Storage.StudioPaths.McpOAuthFile,
        SharpMind.Studio.Core.Storage.StudioPaths.McpOAuthKeyFile));
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Mcp.McpOAuthClient(
        new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            UseCookies = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        }));
builder.Services.AddSingleton<IMcpOAuthBrowser, SystemOAuthBrowser>();
builder.Services.AddSingleton<IMcpOAuthLoopback, LoopbackOAuthListener>();
builder.Services.AddSingleton<McpOAuthService>();
builder.Services.AddSingleton<SharpMind.Studio.Core.Mcp.IMcpAccessTokenProvider>(services =>
    services.GetRequiredService<McpOAuthService>());
builder.Services.AddSingleton(services =>
    new SharpMind.Studio.Core.Mcp.McpServerHost(
        services.GetRequiredService<SharpMind.Studio.Core.Vault.ISecretResolver>(),
        services.GetRequiredService<SharpMind.Studio.Core.Mcp.IMcpAccessTokenProvider>(),
        TimeProvider.System));
builder.Services.AddHostedService<McpIdleService>();
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Mcp.McpSettingsStore(
        SharpMind.Studio.Core.Storage.StudioPaths.Projects));
builder.Services.AddScoped<ToolIoGate>();
builder.Services.AddSingleton(_ =>
    new SharpMind.Studio.Core.Training.ModelToolPermissionStore(
        SharpMind.Studio.Core.Storage.StudioPaths.Projects));
builder.Services.AddScoped<TuneRunnerService>();
builder.Services.AddScoped<ModelTuneService>();
builder.Services.AddSingleton<StudioTrainingService>();
builder.Services.AddSingleton<SharpMind.Studio.Core.Work.WorkBackgroundProcessManager>();
builder.Services.AddSingleton<StudioConversionService>();
builder.Services.AddSingleton<StudioExamService>();
builder.Services.AddSingleton<StudioEvalService>();
builder.Services.AddSingleton<StudioRehearsalService>();
#if SHARPMIND_SOURCE
builder.Services.AddSingleton<StudioLayerLabService>();
builder.Services.AddSingleton<StudioQuantizationLabService>();
builder.Services.AddSingleton<StudioVisualizerService>();
builder.Services.AddSingleton<StudioLatentService>();
#endif
builder.Services.AddScoped<StudioDeviceAccess>();
builder.Services.AddScoped<ShareService>();
builder.Services.AddScoped<GuestSettingsService>();
builder.Services.AddScoped<PathPickerService>();
builder.Services.AddScoped<StudioWorkService>();
builder.Services.AddScoped<StudioA2uiService>();
builder.Services.AddScoped<StudioChatService>();
builder.Services.AddScoped<DataFactoryService>();
builder.Services.AddScoped<HuggingFaceService>();
builder.Services.AddScoped<HuggingFacePublishService>();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// Reconnect a saved session before the first render. Skipped entirely when signed out, so a
// cold start with no account makes no network call.
if (app.Services.GetRequiredService<ITokenStore>().RefreshToken is { Length: > 0 })
    await app.Services.GetRequiredService<RegistrySession>().TryRestoreAsync();

var mcpHost = app.Services.GetRequiredService<SharpMind.Studio.Core.Mcp.McpServerHost>();
mcpHost.ClientCapabilities = A2uiMcp.Capabilities();
mcpHost.CallMeta = A2uiMcp.CallMeta();

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseMiddleware<OriginGuardMiddleware>();
app.UseMiddleware<GatewayAuthMiddleware>();
app.UseMiddleware<GatewayProxyMiddleware>();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapGatewayEndpoints();
app.MapComputeEndpoints();
app.MapCompanyEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();












