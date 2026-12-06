using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Layout;
using MosnadFood.Web.Components.Pages.Auth;
using MosnadFood.Web.Components.UI.Feedback;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Notifications;

namespace MosnadFood.WebTests;

public sealed class SnackbarAndLoginTests
{
    [Fact]
    public void SnackbarService_SupportsAllFourSeveritiesDeduplicationQueueAndManualDismiss()
    {
        using var service = new SnackbarService();

        var firstId = service.ShowSuccess("تم حفظ الطلب بنجاح");
        var duplicateId = service.ShowSuccess("تم حفظ الطلب بنجاح");
        Assert.Equal(firstId, duplicateId);
        Assert.Single(service.Items);

        var errorId = service.ShowError(new ApiError(
            401,
            ApiErrorCodeCatalog.AuthInvalidCredentials,
            ApiErrorCategory.Unauthorized,
            "اسم المستخدم أو كلمة المرور غير صحيحة."));
        var warnId = service.ShowWarning("تحذير الجلسة");
        var infoId = service.ShowInfo("معلومة إضافية");

        Assert.NotEqual(firstId, errorId);
        Assert.Equal(3, service.Items.Count);
        Assert.Equal(1, service.QueuedCount);
        Assert.Equal(SnackbarSeverity.Success, service.Items[0].Severity);
        Assert.Equal(SnackbarSeverity.Error, service.Items[1].Severity);
        Assert.Equal(SnackbarSeverity.Warning, service.Items[2].Severity);

        // Duplicate while still queued returns queued Id instead of duplicating.
        var queuedDupId = service.ShowInfo("معلومة إضافية");
        Assert.Equal(infoId, queuedDupId);
        Assert.Equal(1, service.QueuedCount);

        service.Dismiss(firstId);
        Assert.Equal(3, service.Items.Count);
        Assert.Equal(0, service.QueuedCount);
        Assert.Contains(service.Items, x => x.Id == infoId && x.Severity == SnackbarSeverity.Info);

        // Rate-limited ApiError maps to Warning severity.
        service.Clear();
        Assert.Empty(service.Items);
        var rateId = service.ShowError(new ApiError(
            429,
            ApiErrorCodeCatalog.RateLimitExceeded,
            ApiErrorCategory.RateLimited,
            "تم إرسال عدد كبير من الطلبات.",
            IsRetryable: true));
        Assert.Single(service.Items);
        Assert.Equal(rateId, service.Items[0].Id);
        Assert.Equal(SnackbarSeverity.Warning, service.Items[0].Severity);
    }

    [Fact]
    public void SnackbarService_AutoDismissesAndPromotesUsingTimeProvider()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        using var service = new SnackbarService(time);

        var successId = service.ShowSuccess("تم تسجيل الدخول بنجاح");
        var errorId = service.ShowError("تعذر الاتصال بالخادم");
        var thirdId = service.ShowInfo("رسالة ثالثة");
        var queuedId = service.ShowInfo("رسالة بالانتظار");

        Assert.Equal(3, service.Items.Count);
        Assert.Equal(1, service.QueuedCount);

        // Just before closing grace (3800 - 180 = 3620ms) item stays open
        time.Advance(TimeSpan.FromMilliseconds(3600));
        Assert.False(service.Items.First(x => x.Id == successId).IsClosing);

        // At 3650ms success enters graceful closing state
        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.True(service.Items.First(x => x.Id == successId).IsClosing);

        // At 3800ms success removes and promotes queued message
        time.Advance(TimeSpan.FromMilliseconds(150));
        Assert.DoesNotContain(service.Items, x => x.Id == successId);
        Assert.Contains(service.Items, x => x.Id == queuedId);
        Assert.Equal(0, service.QueuedCount);

        // Info thirdId expires at 4200ms while Error remains until 6500ms
        time.Advance(TimeSpan.FromMilliseconds(350));
        Assert.Contains(service.Items, x => x.Id == errorId);
        Assert.Contains(service.Items, x => x.Id == thirdId);

        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.DoesNotContain(service.Items, x => x.Id == thirdId);
        Assert.Contains(service.Items, x => x.Id == errorId);

        // At 6500ms Error auto-dismisses while promoted queuedId stays until 8000ms
        time.Advance(TimeSpan.FromMilliseconds(2250));
        Assert.DoesNotContain(service.Items, x => x.Id == errorId);
        Assert.Contains(service.Items, x => x.Id == queuedId);
    }

    [Fact]
    public async Task SnackbarHost_RendersAllVariantsAccessibilityAttributesAndBottomNavClearance()
    {
        using var snackbar = new SnackbarService();
        snackbar.ShowSuccess("تم الحفظ");
        snackbar.ShowError("خطأ في الطلب");
        snackbar.ShowWarning("تنبيه مهلة");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISnackbarService>(snackbar);

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<SnackbarHost>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(SnackbarHost.HasBottomNav)] = true
                }));
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains("mf-snackbar-viewport--above-nav", html, StringComparison.Ordinal);
        Assert.Contains("mf-snackbar--success", html, StringComparison.Ordinal);
        Assert.Contains("mf-snackbar--error", html, StringComparison.Ordinal);
        Assert.Contains("mf-snackbar--warning", html, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"assertive\"", html, StringComparison.Ordinal);
        Assert.Contains("إغلاق الإشعار", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginPage_RendersMinimalAuthenticUiAndRoutesExpiredReasonToGlobalSnackbar()
    {
        using var snackbar = new SnackbarService();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(PortalPolicies.Configure);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISnackbarService>(snackbar);
        services.AddSingleton<NavigationManager>(new TestNavigationManager("https://localhost:7076/auth/login?reason=expired"));
        var errorLogger = new CapturingErrorBoundaryLogger();
        services.AddSingleton<IErrorBoundaryLogger>(errorLogger);
        services.AddSingleton<IAuthSessionAccessor>(new CircuitAuthSessionAccessor());
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        services.AddSingleton<IAuthWorkflowService>(new NoopAuthWorkflowService());

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var loginFragment = (RenderFragment)(builder =>
            {
                builder.OpenComponent<Login>(0);
                builder.CloseComponent();
            });

            var layoutParameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingAuthenticationState.ChildContent)] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<AuthLayout>(0);
                    builder.AddAttribute(1, nameof(LayoutComponentBase.Body), loginFragment);
                    builder.CloseComponent();
                })
            });

            var output = await htmlRenderer.RenderComponentAsync<CascadingAuthenticationState>(layoutParameters);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Null(errorLogger.LastException);
        Assert.Contains("/image/logo.png", html, StringComparison.Ordinal);
        Assert.Contains("أهلًا بك", html, StringComparison.Ordinal);
        Assert.Contains("اسم المستخدم", html, StringComparison.Ordinal);
        Assert.Contains("كلمة المرور", html, StringComparison.Ordinal);
        Assert.Contains("تسجيل الدخول", html, StringComparison.Ordinal);
        Assert.Contains("إظهار كلمة المرور", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group--has-leading", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group--has-addon", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group--lg", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group__leading", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group__control", html, StringComparison.Ordinal);
        Assert.Contains("mf-input-group__addon", html, StringComparison.Ordinal);
        Assert.DoesNotContain("dir=\"auto\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", html, StringComparison.Ordinal);

        Assert.Single(snackbar.Items);
        Assert.Equal(SnackbarSeverity.Warning, snackbar.Items[0].Severity);
        Assert.Contains("انتهت صلاحية الجلسة", html, StringComparison.Ordinal);
    }

    [Fact]
    public void DesignSystemCss_DefinesRtlDesktopMobileBottomNavAndReducedMotionRulesForSnackbarAndLogin()
    {
        var cssPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "MosnadFood.Web", "wwwroot", "css", "design-system", "mosnadfood.css"));

        var css = File.ReadAllText(cssPath);
        Assert.Contains(".mf-snackbar-viewport", css, StringComparison.Ordinal);
        Assert.Contains("inset-inline-end: var(--mf-space-6)", css, StringComparison.Ordinal);
        Assert.Contains(".mf-snackbar-viewport--above-nav", css, StringComparison.Ordinal);
        Assert.Contains(".mf-snackbar--success", css, StringComparison.Ordinal);
        Assert.Contains(".mf-snackbar--error", css, StringComparison.Ordinal);
        Assert.Contains(".mf-snackbar--warning", css, StringComparison.Ordinal);
        Assert.Contains(".mf-snackbar--info", css, StringComparison.Ordinal);
        Assert.Contains(".mf-login-panel", css, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion: reduce)", css, StringComparison.Ordinal);

        // Shared Input / PasswordInput RTL & logical property assertions
        Assert.Contains("[dir=\"rtl\"] .mf-input", css, StringComparison.Ordinal);
        Assert.Contains("padding-inline-start: var(--mf-space-3)", css, StringComparison.Ordinal);
        Assert.Contains("padding-inline-end: var(--mf-space-2)", css, StringComparison.Ordinal);
        Assert.Contains(".mf-input-group__leading", css, StringComparison.Ordinal);
        Assert.Contains(".mf-input-group__control", css, StringComparison.Ordinal);
        Assert.Contains(".mf-input-group__addon", css, StringComparison.Ordinal);
        Assert.Contains(".mf-input:-webkit-autofill", css, StringComparison.Ordinal);
        Assert.Contains(".mf-btn--icon.mf-btn--sm", css, StringComparison.Ordinal);
        Assert.Contains(".mf-password-rules", css, StringComparison.Ordinal);
        Assert.Contains(".mf-password-match", css, StringComparison.Ordinal);
        Assert.Contains(".mf-auth-secondary", css, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangePasswordPage_RendersMandatoryAndVoluntaryStatesConsistentlyWithoutEmbeddedAlerts()
    {
        var mandatoryHtml = await RenderChangePasswordAsync(mustChangePassword: true, ["Employee"]);
        Assert.Contains("mf-auth-layout", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("/image/logo.png", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("تغيير كلمة المرور", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("اختر كلمة مرور جديدة للمتابعة", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("كلمة المرور الحالية", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("كلمة المرور الجديدة", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("تأكيد كلمة المرور", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("حفظ كلمة المرور", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("7 إلى 128 خانة", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("دون حروف أو أرقام عربية", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("mf-input-group--has-leading", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("mf-input-group--has-addon", mandatoryHtml, StringComparison.Ordinal);
        Assert.Contains("تسجيل الخروج", mandatoryHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("العودة للبوابة", mandatoryHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", mandatoryHtml, StringComparison.Ordinal);

        var voluntaryHtml = await RenderChangePasswordAsync(mustChangePassword: false, ["Admin"]);
        Assert.Contains("أدخل كلمة المرور الحالية ثم الجديدة", voluntaryHtml, StringComparison.Ordinal);
        Assert.Contains("العودة للبوابة", voluntaryHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", voluntaryHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SnackbarHost_ConsumesPendingPostNavigationFlashOnFirstRender()
    {
        using var snackbar = new SnackbarService();
        var js = new StubFlashJsRuntime(new PendingFlashPayload((int)SnackbarSeverity.Success, "تم تحديث كلمة المرور بنجاح", null));

        await SnackbarHost.TryRestorePendingFlashAsync(snackbar, js);

        Assert.Single(snackbar.Items);
        Assert.Equal(SnackbarSeverity.Success, snackbar.Items[0].Severity);
        Assert.Equal("تم تحديث كلمة المرور بنجاح", snackbar.Items[0].Message);
    }

    private static async Task<string> RenderChangePasswordAsync(bool mustChangePassword, IReadOnlyList<string> roles)
    {
        using var snackbar = new SnackbarService();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(PortalPolicies.Configure);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISnackbarService>(snackbar);
        services.AddSingleton<IJSRuntime>(new StubFlashJsRuntime(null));
        services.AddSingleton<NavigationManager>(new TestNavigationManager("https://localhost:7076/auth/change-password"));

        var errorLogger = new CapturingErrorBoundaryLogger();
        services.AddSingleton<IErrorBoundaryLogger>(errorLogger);

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto(
            "test-token",
            DateTimeOffset.UtcNow.AddMinutes(30),
            mustChangePassword,
            new CurrentUserDto(
                Guid.NewGuid(),
                "ahmad",
                "أحمد علي",
                "777111222",
                null,
                Gender.Male,
                roles,
                true,
                mustChangePassword)));
        services.AddSingleton<IAuthSessionAccessor>(session);
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        services.AddSingleton<IAuthWorkflowService>(new ValidSessionAuthWorkflowService());

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var pageFragment = (RenderFragment)(builder =>
            {
                builder.OpenComponent<ChangePassword>(0);
                builder.CloseComponent();
            });

            var layoutParameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingAuthenticationState.ChildContent)] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<AuthLayout>(0);
                    builder.AddAttribute(1, nameof(LayoutComponentBase.Body), pageFragment);
                    builder.CloseComponent();
                })
            });

            var output = await htmlRenderer.RenderComponentAsync<CascadingAuthenticationState>(layoutParameters);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Null(errorLogger.LastException);
        return html;
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string uri)
        {
            Initialize("https://localhost:7076/", uri);
        }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class ValidSessionAuthWorkflowService : IAuthWorkflowService
    {
        public Task<AuthActionOutcome> LoginAsync(LoginRequestDto request, string? returnUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthActionOutcome(false, null, null));

        public Task<AuthActionOutcome> ChangePasswordAsync(ChangePasswordRequestDto request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthActionOutcome(false, null, null));

        public Task<string> LogoutAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AuthRedirectResolver.SignOutSessionEndpoint);

        public Task<bool> EnsureCircuitInitializedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public void ResetCircuitVerification()
        {
        }
    }

    private sealed record PendingFlashPayload(int Severity, string Message, string? Title);

    private sealed class StubFlashJsRuntime(PendingFlashPayload? flash) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (string.Equals(identifier, "mfSnackbarFlash.consume", StringComparison.Ordinal) && flash is not null)
            {
                var json = JsonSerializer.Serialize(flash);
                return ValueTask.FromResult(JsonSerializer.Deserialize<TValue>(json)!);
            }

            return ValueTask.FromResult(default(TValue)!);
        }
    }

    private sealed class CapturingErrorBoundaryLogger : IErrorBoundaryLogger
    {
        public Exception? LastException { get; private set; }

        public ValueTask LogErrorAsync(Exception exception)
        {
            LastException = exception;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoopAuthWorkflowService : IAuthWorkflowService
    {
        public Task<AuthActionOutcome> LoginAsync(LoginRequestDto request, string? returnUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthActionOutcome(false, null, null));

        public Task<AuthActionOutcome> ChangePasswordAsync(ChangePasswordRequestDto request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthActionOutcome(false, null, null));

        public Task<string> LogoutAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AuthRedirectResolver.SignOutSessionEndpoint);

        public Task<bool> EnsureCircuitInitializedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public void ResetCircuitVerification()
        {
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _utcNow = startUtc;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return _utcNow;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime);
            lock (_lock)
            {
                _timers.Add(timer);
            }
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> dueTimers;
            lock (_lock)
            {
                _utcNow = _utcNow.Add(delta);
                dueTimers = _timers.Where(t => !t.Disposed && !t.Fired && t.DueAtUtc <= _utcNow).ToList();
            }

            foreach (var timer in dueTimers)
            {
                timer.Trigger();
            }
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                DueAtUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? DateTimeOffset.MaxValue
                    : owner.GetUtcNow().Add(dueTime);
            }

            public DateTimeOffset DueAtUtc { get; private set; }
            public bool Fired { get; private set; }
            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                DueAtUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? DateTimeOffset.MaxValue
                    : _owner.GetUtcNow().Add(dueTime);
                Fired = false;
                return true;
            }

            public void Trigger()
            {
                if (Disposed || Fired) return;
                Fired = true;
                _callback(_state);
            }

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
