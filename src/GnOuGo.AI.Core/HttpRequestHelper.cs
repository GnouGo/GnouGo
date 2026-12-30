using System.Security.Cryptography;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace GnOuGo.AI.Core;

/// <summary>
/// Reusable helpers for building and sending HTTP requests to AI APIs.
/// </summary>
public static class HttpRequestHelper
{
    public const string RetryOwnerHeader = "X-GnOuGo-Retry-Owner";
    public const string JournalRetryOwner = "physical-journal-v1";

    public static LLMHttpFailureClassification ClassifyRejection(HttpStatusCode status, string body)
        => LLMProviderFailureClassifier.ClassifyResponse(status, body, permanentFirst: true);

    internal const string CompletedDecision = "completed; no retry";
    private const int MaxErrorBodyCharacters = 64 * 1024;
    private const string ExceptionRetryMetadataKey = "gnougo.llm.retry_metadata";
    private static readonly ConditionalWeakTable<HttpResponseMessage, LLMHttpRetryMetadata> RetryMetadata = new();
    private static readonly HttpRequestOptionsKey<byte[]> LegacyReceiptBody = new("gnougo.llm.legacy_receipt_body");

    // Only providers whose older builders omitted an output bound may supply the exact old body.
    // This permits receipt-only recovery; it never authorizes sending that older unbounded body.
    internal static void AllowLegacyReceipt(HttpRequestMessage request, byte[] exactOlderBody)
        => request.Options.Set(LegacyReceiptBody, exactOlderBody);

    /// <summary>Creates a GET request.</summary>
    public static HttpRequestMessage CreateGet(string url)
        => new(HttpMethod.Get, url);

    /// <summary>Creates a POST request with JSON payload.</summary>
    public static HttpRequestMessage CreateJsonPost(string url, byte[] jsonPayload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new ByteArrayContent(jsonPayload);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return req;
    }

    /// <summary>Sets the Bearer authorization header on the request.</summary>
    public static void SetBearerAuth(HttpRequestMessage req, string apiKey)
        => req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

    /// <summary>Reads a bounded response body as a string for safe error classification.</summary>
    public static async Task<string> ReadErrorBodyAsync(HttpResponseMessage resp, CancellationToken ct = default)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
        var buffer = new char[4_096];
        var builder = new StringBuilder();
        while (builder.Length < MaxErrorBodyCharacters)
        {
            var remaining = Math.Min(buffer.Length, MaxErrorBodyCharacters - builder.Length);
            var read = await reader.ReadAsync(buffer.AsMemory(0, remaining), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }

    public static Task<HttpResponseMessage> SendGenerationAsync(HttpClient http, Func<HttpRequestMessage> requestFactory,
        LLMProviderRetryPolicyOptions retryPolicy, CancellationToken ct = default)
        => SendWithServerErrorRetryAsync(http, requestFactory, HttpCompletionOption.ResponseHeadersRead,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "native model generation", retryPolicy, ct);

    internal static Task<HttpResponseMessage> SendWithServerErrorRetryAsync(
        HttpClient http,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        ILogger logger,
        string operationName,
        CancellationToken ct)
        => SendWithTransientRetryAsync(
            http,
            requestFactory,
            completionOption,
            logger,
            operationName,
            new LLMProviderRetryPolicyOptions(),
            static (delay, cancellationToken) => Task.Delay(delay, LLMHttpRetryContext.Current?.Time ?? TimeProvider.System, cancellationToken),
            static upperBound => TimeSpan.FromMilliseconds(Random.Shared.NextInt64(0, (long)upperBound.TotalMilliseconds + 1)),
            static () => (LLMHttpRetryContext.Current?.Time ?? TimeProvider.System).GetUtcNow(),
            ct);

    internal static Task<HttpResponseMessage> SendWithServerErrorRetryAsync(
        HttpClient http,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        ILogger logger,
        string operationName,
        LLMProviderRetryPolicyOptions retryPolicy,
        CancellationToken ct)
        => SendWithTransientRetryAsync(
            http,
            requestFactory,
            completionOption,
            logger,
            operationName,
            retryPolicy,
            static (delay, cancellationToken) => Task.Delay(delay, LLMHttpRetryContext.Current?.Time ?? TimeProvider.System, cancellationToken),
            static upperBound => TimeSpan.FromMilliseconds(Random.Shared.NextInt64(0, (long)upperBound.TotalMilliseconds + 1)),
            static () => (LLMHttpRetryContext.Current?.Time ?? TimeProvider.System).GetUtcNow(),
            ct);

    // Deterministic seam retained for focused tests.
    internal static Task<HttpResponseMessage> SendWithServerErrorRetryAsync(
        HttpClient http,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        ILogger logger,
        string operationName,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        CancellationToken ct)
        => SendWithTransientRetryAsync(
            http,
            requestFactory,
            completionOption,
            logger,
            operationName,
            new LLMProviderRetryPolicyOptions(),
            delayAsync,
            static upperBound => upperBound,
            static () => (LLMHttpRetryContext.Current?.Time ?? TimeProvider.System).GetUtcNow(),
            ct);

    internal static Task<HttpResponseMessage> SendWithTransientRetryAsync(
        HttpClient http,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        ILogger logger,
        string operationName,
        LLMProviderRetryPolicyOptions retryPolicy,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<TimeSpan, TimeSpan> jitter,
        Func<DateTimeOffset> utcNow,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(retryPolicy);
        return SendCoreAsync(
            http,
            requestFactory,
            completionOption,
            logger,
            operationName,
            retryPolicy,
            delayAsync,
            jitter,
            utcNow,
            ct);
    }

    private static async Task<HttpResponseMessage> SendCoreAsync(
        HttpClient http,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        ILogger logger,
        string operationName,
        LLMProviderRetryPolicyOptions retryPolicy,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<TimeSpan, TimeSpan> jitter,
        Func<DateTimeOffset> utcNow,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(requestFactory);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);
        ArgumentNullException.ThrowIfNull(delayAsync);
        ArgumentNullException.ThrowIfNull(jitter);
        ArgumentNullException.ThrowIfNull(utcNow);

        if (retryPolicy.MaxAttempts < 1 || retryPolicy.MaxUncertainRetries < 0 || retryPolicy.AttemptTimeoutMilliseconds <= 0)
            throw new ArgumentException("Invalid HTTP retry limits.");
        using var template = requestFactory();
        template.Options.TryGetValue(LLMTransportResolver.SelectionKey, out var transport);
        var streaming = transport?.IsStreaming == true;
        template.Options.TryGetValue(LLMTransportResolver.StructuredContentKey, out var structuredContent);
        var context = template.Method == HttpMethod.Get ? null : LLMHttpRetryContext.Current;
        var confirmedOnly = context?.PolicyOverride is not null;
        if (context?.PolicyOverride is { } capturedPolicy)
        {
            var attemptLimit = retryPolicy.MaxAttempts;
            retryPolicy = capturedPolicy.Clone();
            // An explicit single-attempt request remains stricter than the captured allowance.
            retryPolicy.MaxAttempts = Math.Min(attemptLimit, retryPolicy.MaxAttempts);
        }
        var safeToRepeat = template.Method == HttpMethod.Get || context is not null;
        var payload = template.Content is null ? "" : await template.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(template.Method + "\n" + template.RequestUri + "\n" + payload)));
        var state = context is null ? new LLMHttpRetryState { Fingerprint = fingerprint }
            : await context.LoadAsync(ct).ConfigureAwait(false) ?? new LLMHttpRetryState { Fingerprint = fingerprint };
        var independentLimit = context?.IndependentGenerationMaxElapsedMilliseconds;
        var independentClock = System.Diagnostics.Stopwatch.StartNew();
        var independentDeadline = independentLimit is { } total
            ? (state.Attempts.FirstOrDefault()?.StartedAtUtc ?? utcNow()) + TimeSpan.FromMilliseconds(total) : (DateTimeOffset?)null;
        TimeSpan IndependentRemaining() => independentDeadline is { } due
            ? TimeSpan.FromMilliseconds(Math.Min((due - utcNow()).TotalMilliseconds,
                independentLimit!.Value - independentClock.Elapsed.TotalMilliseconds)) : TimeSpan.MaxValue;
        if (state.Attempts.Count == 0 && state.Fingerprint.Length == 0) state.Fingerprint = fingerprint;
        if (state.Fingerprint != fingerprint)
        {
            if (!streaming && state.Transport is null && template.Options.TryGetValue(LegacyReceiptBody, out var olderBody) &&
                state.Fingerprint == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(template.Method + "\n" + template.RequestUri + "\n" + Encoding.UTF8.GetString(olderBody)))) &&
                state.Attempts.LastOrDefault() is { Status: >= 200 and < 300, Failure: null, Body: not null } completed &&
                completed.ResponseBodyComplete != false && completed.PartialBody is null && completed.PartialBodyBase64 is null)
            {
                var retained = Restore(completed, completed.Status.Value);
                SetRetryMetadata(retained, new(state.Attempts.Count, false, null, null, null));
                return retained; // No journal rewrite, dispatch, retry or settlement here.
            }
            throw new InvalidOperationException("The reserved HTTP operation changed.");
        }
        if (state.Attempts.Count == 0)
        {
            state.RequestMethod = template.Method.Method;
            // Authentication headers, URL credentials and query strings never enter inspection evidence.
            state.Endpoint = template.RequestUri?.GetLeftPart(UriPartial.Path);
            if (template.RequestUri is { } endpoint && !string.IsNullOrEmpty(endpoint.UserInfo))
                state.Endpoint = new UriBuilder(endpoint) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Path);
            state.RequestBody = payload;
            state.Transport = transport;
        }
        var background = transport?.Protocol == LLMTransportResolver.Responses &&
            JsonNode.Parse(payload)?["background"]?.GetValue<bool>() == true;
        Exception? originalFailure = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var previous = state.Attempts.LastOrDefault();
            if (previous?.Failure == StructuredOutputStalledException.Failure)
            {
                if (originalFailure is not StructuredOutputStalledException stall) throw new InvalidOperationException(
                    "A retained whitespace stall cannot authorize dispatch after interruption.");
                // Repeated padding is a stop signal only. Closing an Ollama stream
                // before done:true also leaves its outcome and consumption unknown.
                var stopOnly = stall.Accumulated || transport?.Protocol == LLMTransportResolver.OllamaChat;
                var regenerate = !stopOnly && context?.MaxStructuralWhitespaceRegenerations == 1 && previous.UsageKnown != true &&
                    state.Attempts.Count < retryPolicy.MaxAttempts &&
                    state.Attempts.Count(a => a.Failure == StructuredOutputStalledException.Failure) == 1;
                previous.RetryDecision = stopOnly ? "blocked; structural whitespace without terminal receipt" :
                    regenerate ? StructuredOutputStalledException.Regenerate : "blocked; structural whitespace regeneration exhausted";
                await SaveAsync(ct).ConfigureAwait(false);
                if (!regenerate) throw stall;
            }
            else if (previous is not null)
            {
                // A fired generation timer is authoritative even if UTC clock resolution
                // still shows time remaining. Only a new receipt-recovery invocation may
                // retrieve after that timeout; this invocation must not extend its work.
                if (background && !streaming && previous is { ProviderResponseId: null, Status: >= 200 and < 300, Body: not null } &&
                    JsonNode.Parse(previous.Body) is JsonObject submitted && submitted["status"]?.ToString() is "queued" or "in_progress")
                {
                    previous.ProviderResponseId = submitted["id"]?.GetValue<string>() is { Length: > 0 } id ? id :
                        throw new InvalidDataException("The background response has no receipt identity.");
                    await SaveAsync(CancellationToken.None).ConfigureAwait(false);
                }
                if (background && previous.ProviderResponseId is not null && previous.ProtocolComplete != true && previous.Failure != "cancelled" &&
                    (originalFailure is null || previous.Failure != "timeout"))
                    await RecoverBackgroundResponseAsync(http, template, previous, retryPolicy, () => SaveAsync(CancellationToken.None), delayAsync, jitter, utcNow, originalFailure is null, logger, ct).ConfigureAwait(false);
                if (previous.Failure == "cancelled" || previous.RetryDecision == "cancelled; no retry")
                    throw new OperationCanceledException("The reserved attempt was cancelled; it cannot be retried.", ct);
                // Only a failure observed by this invocation can authorize independent
                // generation. A crash, a loaded unresolved attempt or received usage
                // still requires exact receipt recovery/reconciliation. Each new send
                // gets its own reserved identity and entirely fresh response assembly.
                var independent = independentLimit is not null && template.Method == HttpMethod.Post && originalFailure is not null &&
                    previous.CompletedAtUtc is not null && previous.Failure is "transport" or "timeout" &&
                    previous.Status is null && previous.ObservedStatus is null or >= 200 and < 300 &&
                    previous.Body is null && previous.AssembledBody is null && previous.ProtocolComplete != true && previous.UsageKnown != true &&
                    previous.TerminationStatus is null or "stop" or "end_turn" or "stop_sequence" &&
                    previous.StreamFailure is null && previous.ProviderErrorCode is null;
                if (confirmedOnly && previous.Status is not null && (previous.Body is null || previous.Failure is not null))
                    throw new InvalidOperationException("A confirmed HTTP response requires a complete durably recorded body and outcome.");
                var overload = context?.RetryInterruptedPlanning == true && InterruptedPlanningGeneration.IsOverload(state, previous);
                if (streaming && previous.ObservedStatus is >= 200 and < 300 &&
                    (previous.ProtocolComplete != true || previous.AssembledBody is null) && !independent && !overload)
                {
                    var incomplete = new HttpRequestException("The native stream is incomplete; exact receipt recovery is required before independent generation.", originalFailure);
                    var failureKind = previous.TerminationStatus == "provider_error" && previous.ProviderErrorCode is { } providerCode
                        ? LLMProviderFailureClassifier.ClassifyStreamError(providerCode)
                        : previous.Failure == "timeout" ? LLMProviderFailureKind.Timeout : LLMProviderFailureKind.Transport;
                    incomplete.Data[ExceptionRetryMetadataKey] = new LLMHttpRetryMetadata(state.Attempts.Count, false, null,
                        failureKind, previous.ProviderErrorCode, FailurePhase: previous.FailurePhase ?? "response_body", PhysicalRequestId: previous.Id, ProviderRequestIdHash: previous.ProviderRequestIdHash);
                    throw incomplete;
                }
                var response = previous.Status is { } code ? Restore(previous, code) : null;
                var classification = response is null ? null : LLMProviderFailureClassifier.ClassifyResponse(response.StatusCode, previous.Body ?? "", permanentFirst: true);
                var uncertain = response is null && !overload;
                var providerDelay = previous.ProviderRetryDelay ?? (response is null ? null : ProviderRetryDelay.Read(response.Headers, previous.CompletedAtUtc ?? utcNow()));
                var retryAfter = providerDelay?.Remaining(utcNow());
                var retryable = response is not null
                    ? safeToRepeat && (confirmedOnly ? ConfirmedTransient(response.StatusCode, classification!, retryAfter)
                        : IsRetryableStatus(response.StatusCode) && classification!.Kind is not (LLMProviderFailureKind.QuotaOrBilling or LLMProviderFailureKind.Authentication or LLMProviderFailureKind.Authorization))
                    : overload || independent || !streaming && !confirmedOnly && safeToRepeat && previous.Failure is null or "transport" or "timeout";
                var exhausted = state.Attempts.Count >= retryPolicy.MaxAttempts || uncertain &&
                    state.Attempts.Count(a => a.Status is null && !InterruptedPlanningGeneration.IsOverload(state, a)) > retryPolicy.MaxUncertainRetries;
                var delay = !retryable || exhausted || response?.IsSuccessStatusCode == true ? TimeSpan.Zero : previous.NotBefore is { } due ? due - utcNow() : retryAfter ?? CalculateJitterDelay(retryPolicy, state.Attempts.Count, jitter);
                if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                var waitReserved = previous.NotBefore is not null && previous.WaitReserved != false;
                exhausted |= delay.TotalMilliseconds > retryPolicy.MaxTotalDelayMilliseconds ||
                    !waitReserved && state.DelayMilliseconds + delay.TotalMilliseconds > retryPolicy.MaxTotalDelayMilliseconds;
                var durationExhausted = independentLimit is not null &&
                    (previous.IndependentGenerationDurationExhausted == true || IndependentRemaining() <= delay);
                exhausted |= durationExhausted;
                var metadata = new LLMHttpRetryMetadata(state.Attempts.Count, retryable && exhausted, ToMilliseconds(providerDelay?.Remaining(providerDelay.ObservedAtUtc)),
                    classification?.Kind ?? (overload ? LLMProviderFailureKind.ServiceUnavailable : previous.Failure == "permanent" ? LLMProviderFailureKind.Unknown : previous.Failure == "timeout" ? LLMProviderFailureKind.Timeout : LLMProviderFailureKind.Transport), classification?.SafeProviderCode ?? previous.ProviderErrorCode,
                    providerDelay?.NotBeforeUtc ?? previous.NotBefore, previous.FailurePhase ?? (previous.Status >= 400 ? "provider_rejection" : null), previous.Id, previous.ProviderRequestIdHash);
                var decision = response?.IsSuccessStatusCode == true ? CompletedDecision :
                    durationExhausted ? "blocked; captured generation duration exhausted" :
                    uncertain && confirmedOnly && !independent ? "blocked; uncertain outcome" :
                    !retryable ? "blocked; nonretryable outcome" : exhausted ? "blocked; captured retry allowance exhausted" :
                    overload ? InterruptedPlanningGeneration.RetryDecision :
                    independent ? "abandoned; independent tool-free generation retry" : "retry; captured transient-response policy";
                if (retryable && exhausted && previous.NotBefore is null && (providerDelay is not null || delay > TimeSpan.Zero))
                {
                    previous.NotBefore = providerDelay?.NotBeforeUtc ?? utcNow() + delay;
                    previous.WaitReserved = false;
                    metadata = metadata with { NotBeforeUtc = previous.NotBefore };
                }
                if (previous.RetryDecision != decision)
                { previous.RetryDecision = decision; await SaveAsync(ct).ConfigureAwait(false); }
                if (response is not null && (response.IsSuccessStatusCode || !retryable || exhausted))
                {
                    SetRetryMetadata(response, metadata);
                    if (exhausted && retryable) logger.LogError("Transient HTTP recovery exhausted during {OperationName}. StatusCode={StatusCode} AttemptCount={AttemptCount} RetryExhausted={RetryExhausted} ElapsedMs={ElapsedMs} RequestedDelayMs={RequestedDelayMs} NotBeforeUtc={NotBeforeUtc} PhysicalRequest={RequestId}",
                        operationName, previous.Status, state.Attempts.Count, true, state.DelayMilliseconds, metadata.RetryAfterMilliseconds, metadata.NotBeforeUtc, previous.Id);
                    return response;
                }
                response?.Dispose();
                if (!retryable || exhausted)
                {
                    if (previous.Failure == "cancelled") throw new OperationCanceledException("The reserved attempt was cancelled; it cannot be retried.", ct);
                    Exception failure = previous.Failure == "timeout"
                        ? new TimeoutException($"{operationName} timed out after {Math.Min(http.Timeout == Timeout.InfiniteTimeSpan ? double.MaxValue : http.Timeout.TotalMilliseconds, retryPolicy.AttemptTimeoutMilliseconds) / 1000:0.###} seconds.", originalFailure)
                        : new HttpRequestException("HTTP transport recovery stopped.", originalFailure);
                    failure.Data[ExceptionRetryMetadataKey] = metadata;
                    throw failure;
                }
                if (!waitReserved)
                {
                    previous.NotBefore ??= utcNow() + delay;
                    previous.WaitReserved = true;
                    state.DelayMilliseconds += delay.TotalMilliseconds;
                    await SaveAsync(ct).ConfigureAwait(false);
                }
                logger.LogWarning("Retrying {OperationName} after HTTP {StatusCode}. Attempt {Attempt}, waiting {BackoffMs} ms until {NotBeforeUtc}, request {RequestId}, uncertain {Uncertain}",
                    operationName, previous.Status, state.Attempts.Count, delay.TotalMilliseconds, previous.NotBefore, previous.Id, uncertain);
                try { await delayAsync(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    if (!independent) previous.Failure = "cancelled";
                    previous.RetryDecision = "cancelled; no retry";
                    await SaveAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }

            ct.ThrowIfCancellationRequested();
            var started = utcNow();
            var attemptAllowance = EffectiveAttemptTimeout(http, retryPolicy);
            var generationLimitedAttempt = false;
            if (independentLimit is not null)
            {
                var remaining = IndependentRemaining();
                if (remaining <= TimeSpan.Zero) throw new TimeoutException("The captured independent-generation duration is exhausted.");
                if (remaining <= attemptAllowance) { attemptAllowance = remaining; generationLimitedAttempt = true; }
            }
            var attempt = new LLMHttpAttempt { Id = (context?.RequestId ?? "http") + ":" + Guid.NewGuid().ToString("N"), StartedAtUtc = started,
                DeadlineAtUtc = started + attemptAllowance };
            state.Attempts.Add(attempt);
            // Hosts reserve possible usage atomically with this identity before dispatch.
            await SaveAsync(ct).ConfigureAwait(false);
            using var request = requestFactory();
            if (context is not null)
            {
                request.Headers.Remove(RetryOwnerHeader);
                request.Headers.TryAddWithoutValidation(RetryOwnerHeader, JournalRetryOwner);
            }
            request.Headers.Remove("X-Client-Request-Id");
            request.Headers.TryAddWithoutValidation("X-Client-Request-Id", attempt.Id);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // ResponseHeadersRead ends HttpClient's own timeout at the headers. Retain
            // its stricter caller deadline throughout body consumption as well.
            var remainingAttempt = attempt.DeadlineAtUtc!.Value - utcNow();
            if (remainingAttempt <= TimeSpan.Zero) timeout.Cancel();
            else timeout.CancelAfter(remainingAttempt);
            HttpResponseMessage? received = null;
            var partial = new StringBuilder();
            CapturedResponseStream? capturedStream = null;
            try
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (context is not null) attempt.SendInvokedAtUtc = utcNow();
                received = await http.SendAsync(request, context is null && !streaming ? completionOption : HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (context is not null) attempt.HeadersReceivedAtUtc = utcNow();
                attempt.ObservedStatus = (int)received.StatusCode;
                if (!received.IsSuccessStatusCode) attempt.FailurePhase = "provider_rejection";
                attempt.ProviderRetryDelay = ProviderRetryDelay.Read(received.Headers, utcNow());
                if (attempt.ProviderRetryDelay is { Header: "Retry-After" } standard) attempt.RetryAfter = standard.Value;
                attempt.ProviderRequestIdHash = HashProviderRequestId(received);
                attempt.ResponseHttpVersion = received.Version.ToString();
                attempt.ContentType = received.Content.Headers.ContentType?.ToString();
                if (streaming && received.IsSuccessStatusCode)
                {
                    capturedStream = new CapturedResponseStream(
                        await received.Content.ReadAsStreamAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false),
                        attempt, token => SaveAsync(token), utcNow);
                    var media = received.Content.Headers.ContentType?.MediaType;
                    if (transport!.Protocol == LLMTransportResolver.OllamaChat
                        ? media is not ("application/x-ndjson" or "application/ndjson" or "application/json")
                        : media != "text/event-stream")
                    {
                        // Preserve a returned rejection/JSON envelope without silently treating it as streaming success.
                        var rejected = new byte[8192];
                        while (await capturedStream.ReadAsync(rejected, timeout.Token).ConfigureAwait(false) > 0) { }
                        attempt.TerminationStatus = "unexpected_content_type";
                        throw new InvalidDataException("The configured provider did not return the requested native streaming protocol.");
                    }
                    var assembled = await NativeStreamingResponse.ReadAsync(capturedStream, transport.Protocol, attempt,
                        () => capturedStream.CheckpointAsync(timeout.Token), timeout.Token,
                        structuredContent && context?.MaxStructuralWhitespaceRegenerations.HasValue == true).ConfigureAwait(false);
                    timeout.Token.ThrowIfCancellationRequested();
                    attempt.AssembledBody = JsonSerializer.Serialize(assembled, StreamingJsonContext.Default.JsonObject);
                    attempt.Body = capturedStream.CompleteText();
                    attempt.PartialBody = null;
                    attempt.PartialBodyBase64 = null;
                    attempt.ProtocolComplete = true;
                    attempt.ResponseBodyComplete = true;
                }
                else
                {
                    using var bodyReader = new StreamReader(await received.Content.ReadAsStreamAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false));
                    var buffer = new char[4096];
                    int read;
                    while ((read = await bodyReader.ReadAsync(buffer.AsMemory(), timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false)) > 0) partial.Append(buffer, 0, read);
                    attempt.Body = partial.ToString();
                    attempt.ResponseBodyComplete = true;
                }
                attempt.Status = (int)received.StatusCode;
            }
            catch (OperationCanceledException ex)
            {
                originalFailure = ex;
                // The native reader's outer WaitAsync can observe cancellation before
                // the underlying ReadAsync continuation. Publish before terminal save;
                // a later stream continuation cannot rewrite that observation.
                if (capturedStream is not null)
                    attempt.ObserveReadTermination(LLMHttpReadTermination.FromException(ex, utcNow(), "native_reader"));
                attempt.CancellationSource = ct.IsCancellationRequested ? "caller"
                    : timeout.IsCancellationRequested ? "attempt_deadline" : "other_cancellation";
                attempt.Failure = ct.IsCancellationRequested ? "cancelled" : "timeout";
                // Preserve the fired captured timer across journal restoration even
                // when the UTC clock still reports time before its deadline.
                if (!ct.IsCancellationRequested && timeout.IsCancellationRequested && generationLimitedAttempt)
                    attempt.IndependentGenerationDurationExhausted = true;
            }
            catch (StructuredOutputStalledException ex)
            {
                originalFailure = ex;
                attempt.TerminationStatus = attempt.StreamFailure = StructuredOutputStalledException.Failure;
                attempt.Failure = ct.IsCancellationRequested ? "cancelled" : StructuredOutputStalledException.Failure;
            }
            catch (TimeoutException ex) { originalFailure = ex; attempt.Failure = ct.IsCancellationRequested ? "cancelled" : "timeout"; }
            catch (Exception ex) when (streaming && ex is IOException or InvalidDataException or JsonException)
            {
                originalFailure = ex;
                if (ex is InvalidDataException or JsonException) attempt.StreamFailure = attempt.TerminationStatus == "provider_error" ? "provider_error" : "invalid_protocol";
                attempt.Failure = ct.IsCancellationRequested ? "cancelled" : "transport";
            }
            catch (HttpRequestException ex)
            {
                originalFailure = ex;
                attempt.Failure = ct.IsCancellationRequested ? "cancelled" : IsTransientTransport(ex) ? "transport" : "permanent";
            }
            catch (Exception ex) { originalFailure = ex; attempt.Failure = ct.IsCancellationRequested ? "cancelled" : streaming && attempt.ObservedStatus is >= 200 and < 300 ? "transport" : "permanent"; }
            finally
            {
                attempt.CompletedAtUtc = utcNow();
                if (attempt.Failure is not null) attempt.FailurePhase = received is null ? "response_headers" : "response_body";
                if (attempt.Failure == "cancelled" && ct.IsCancellationRequested)
                    attempt.CancellationSource ??= "caller";
                if (streaming)
                {
                    System.Diagnostics.Activity.Current?.SetTag("gnougo.llm.stream.protocol_complete", attempt.ProtocolComplete == true);
                    System.Diagnostics.Activity.Current?.SetTag("gnougo.llm.stream.termination", attempt.TerminationStatus);
                    System.Diagnostics.Activity.Current?.SetTag("gnougo.llm.stream.usage_known", attempt.UsageKnown);
                }
                if (attempt.Failure == StructuredOutputStalledException.Failure)
                    attempt.RetryDecision = "stopped; structural whitespace in structured content";
                else if (streaming && attempt.ProtocolComplete != true && attempt.ObservedStatus is >= 200 and < 300)
                    attempt.RetryDecision = "blocked; incomplete native stream; exact receipt recovery required";
                else if (attempt.ProtocolComplete == true && attempt.Status is >= 200 and < 300 && attempt.Failure is null)
                    attempt.RetryDecision = CompletedDecision;
                if (ct.IsCancellationRequested) attempt.RetryDecision = "cancelled; no retry";
                if (attempt.Body is null)
                {
                    attempt.ResponseBodyComplete = false;
                    if (capturedStream is not null) capturedStream.Snapshot();
                    else attempt.PartialBody = partial.Length == 0 ? null : partial.ToString();
                }
                capturedStream?.Dispose();
                received?.Dispose();
                System.Diagnostics.Activity.Current?.AddEvent(new System.Diagnostics.ActivityEvent("gnougo.llm.transport.attempt",
                    tags: new System.Diagnostics.ActivityTagsCollection {
                        ["gnougo.llm.transport.attempt"] = state.Attempts.Count,
                        ["gnougo.llm.transport.request_id"] = attempt.Id,
                        ["http.request.method"] = request.Method.Method,
                        ["http.response.status_code"] = attempt.Status,
                        ["error.type"] = attempt.Failure }));
            }
            // A persistence failure is not a transport failure and must never trigger a resend.
            await SaveAsync(CancellationToken.None).ConfigureAwait(false);
            context?.ThrowIfJournalFailed();
            ct.ThrowIfCancellationRequested();
        }

        Task SaveAsync(CancellationToken token) => context?.SaveAsync(state, token) ?? Task.CompletedTask;
    }

    private static TimeSpan EffectiveAttemptTimeout(HttpClient http, LLMProviderRetryPolicyOptions policy)
        => http.Timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromMilliseconds(policy.AttemptTimeoutMilliseconds)
            : TimeSpan.FromMilliseconds(Math.Min(http.Timeout.TotalMilliseconds, policy.AttemptTimeoutMilliseconds));

    // Receipt retrieval continues the same response id. It never creates or reserves another generation.
    private static async Task RecoverBackgroundResponseAsync(HttpClient http, HttpRequestMessage original, LLMHttpAttempt attempt,
        LLMProviderRetryPolicyOptions policy, Func<Task> save, Func<TimeSpan, CancellationToken, Task> delay,
        Func<TimeSpan, TimeSpan> jitter, Func<DateTimeOffset> utcNow, bool allowExpiredReceipt, ILogger logger, CancellationToken ct)
    {
        var endpoint = new UriBuilder(original.RequestUri!) { Path = original.RequestUri!.AbsolutePath.TrimEnd('/') + "/" + Uri.EscapeDataString(attempt.ProviderResponseId!) };
        attempt.ReceiptRetrievals ??= [];
        attempt.StreamFailure ??= attempt.Failure;
        var deadline = attempt.DeadlineAtUtc ?? (attempt.StartedAtUtc ?? utcNow()) + EffectiveAttemptTimeout(http, policy);
        // Historical exact retrieval remains read-only; it cannot finance another POST.
        var remaining = deadline - utcNow();
        if (remaining <= TimeSpan.Zero && !allowExpiredReceipt) throw new TimeoutException("The captured generation deadline expired before receipt recovery.");
        var physicalLimit = EffectiveAttemptTimeout(http, policy);
        if (remaining <= TimeSpan.Zero && physicalLimit > TimeSpan.FromSeconds(30)) physicalLimit = TimeSpan.FromSeconds(30);
        while (attempt.ReceiptRetrievals.Count < 128)
        {
            ct.ThrowIfCancellationRequested();
            var remainingDelay = policy.MaxTotalDelayMilliseconds - attempt.ReceiptRetrievals.Sum(r => r.WaitBeforeMilliseconds ?? 0);
            var waitBefore = TimeSpan.Zero;
            var failures = attempt.ReceiptRetrievals.Count(r => r.Failure is not null || r.Status is >= 400);
            if (attempt.ReceiptRetrievals.Count == 0 && attempt.ProviderRetryDelay is { } initial)
            {
                var requested = initial.Remaining(utcNow());
                if (requested.TotalMilliseconds > remainingDelay)
                    throw CreateFailure("Background receipt retrieval is deferred until the provider permits polling.", (HttpStatusCode)(attempt.ObservedStatus ?? 202),
                        new(1, true, ToMilliseconds(initial.Remaining(initial.ObservedAtUtc)), LLMProviderFailureKind.RateLimited, null,
                            initial.NotBeforeUtc, "receipt_retrieval", attempt.Id, attempt.ProviderRequestIdHash));
                waitBefore = requested;
            }
            if (attempt.ReceiptRetrievals.LastOrDefault() is { } prior)
            {
                var wait = prior.NotBefore - utcNow() ?? TimeSpan.Zero;
                if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
                if (prior.Status is >= 400)
                {
                    var status = (HttpStatusCode)prior.Status.Value;
                    var kind = LLMProviderFailureClassifier.ClassifyResponse(status, prior.Body ?? "", true);
                    var retryable = prior.Body is not null && ConfirmedTransient(status, kind, prior.ProviderRetryDelay?.Remaining(utcNow()));
                    if (!retryable || failures >= policy.MaxAttempts || wait.TotalMilliseconds > remainingDelay)
                        throw CreateFailure("Background receipt retrieval stopped at the provider retry boundary.", status,
                            new(attempt.ReceiptRetrievals.Count, retryable, ToMilliseconds(prior.ProviderRetryDelay?.Remaining(prior.ProviderRetryDelay.ObservedAtUtc)), kind.Kind, kind.SafeProviderCode, prior.NotBefore, prior.FailurePhase ?? "receipt_retrieval", prior.RequestId, prior.ProviderRequestIdHash));
                }
                else if (prior.Status is >= 200 and < 300 && prior.ProviderRetryDelay is { } cooldown && wait.TotalMilliseconds > remainingDelay)
                    throw CreateFailure("Background receipt retrieval is deferred until the provider permits polling.", (HttpStatusCode)prior.Status.Value,
                        new(attempt.ReceiptRetrievals.Count, true, ToMilliseconds(cooldown.Remaining(cooldown.ObservedAtUtc)), LLMProviderFailureKind.RateLimited,
                            null, cooldown.NotBeforeUtc, "receipt_retrieval", prior.RequestId, prior.ProviderRequestIdHash));
                else if (failures >= policy.MaxAttempts)
                    throw new HttpRequestException("The captured background receipt attempt limit was reached.");
                if (prior.Status is >= 400 || prior.ProviderRetryDelay is not null) waitBefore = wait;
                else if (wait > TimeSpan.Zero) await delay(wait, ct).ConfigureAwait(false);
            }
            if (waitBefore > TimeSpan.Zero) await delay(waitBefore, ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(physicalLimit);
            var token = timeout.Token;
            var retrieval = new LLMHttpReceiptRetrieval { StartedAtUtc = utcNow(), RequestId = Guid.NewGuid().ToString("N"),
                WaitBeforeMilliseconds = waitBefore > TimeSpan.Zero ? waitBefore.TotalMilliseconds : null };
            attempt.ReceiptRetrievals.Add(retrieval);
            await save().ConfigureAwait(false);
            try
            {
                using var get = new HttpRequestMessage(HttpMethod.Get, endpoint.Uri);
                foreach (var header in original.Headers)
                    if (header.Key is not ("Accept" or "X-Client-Request-Id")) get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                get.Headers.Remove(RetryOwnerHeader);
                get.Headers.TryAddWithoutValidation(RetryOwnerHeader, JournalRetryOwner);
                get.Headers.TryAddWithoutValidation("X-Client-Request-Id", retrieval.RequestId);
                using var response = await http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                retrieval.Status = (int)response.StatusCode;
                retrieval.ProviderRequestIdHash = HashProviderRequestId(response);
                retrieval.ProviderRetryDelay = ProviderRetryDelay.Read(response.Headers, utcNow());
                retrieval.NotBefore = retrieval.ProviderRetryDelay?.NotBeforeUtc;
                // Bounded full receipt retrieval; never interpret connection EOF as native stream completion.
                using var body = new StreamReader(await response.Content.ReadAsStreamAsync(token).WaitAsync(token).ConfigureAwait(false));
                var text = new StringBuilder(); var buffer = new char[4096]; int count;
                while ((count = await body.ReadAsync(buffer.AsMemory(), token).AsTask().WaitAsync(token).ConfigureAwait(false)) > 0)
                {
                    if (text.Length + count > 16 * 1024 * 1024) throw new InvalidDataException("Retrieved response exceeds the size limit.");
                    text.Append(buffer, 0, count);
                }
                retrieval.Body = text.ToString();
                if (!response.IsSuccessStatusCode)
                {
                    retrieval.FailurePhase = "provider_rejection";
                    retrieval.NotBefore ??= utcNow() + CalculateJitterDelay(policy, failures + 1, jitter);
                }
                else
                {
                    var result = JsonNode.Parse(retrieval.Body) as JsonObject ?? throw new InvalidDataException("Invalid retrieved response.");
                    if (result["id"]?.ToString() != attempt.ProviderResponseId) throw new InvalidDataException("Retrieved response identity mismatch.");
                    var status = result["status"]?.ToString();
                    if (status is "completed" or "incomplete" or "failed")
                    {
                        if (status != "failed" && result["output"] is not JsonArray) throw new InvalidDataException("Retrieved response output is missing.");
                        // Keep an accepted buffered POST and its status immutable. Its terminal
                        // GET receipt is restored through AssembledBody on every later read.
                        attempt.Body ??= retrieval.Body;
                        attempt.AssembledBody = retrieval.Body;
                        attempt.Status ??= (int)response.StatusCode;
                        attempt.Failure = null;
                        attempt.ProtocolComplete = true;
                        attempt.ResponseBodyComplete = true;
                        attempt.TerminationStatus = status;
                        attempt.UsageKnown = result["usage"]?["input_tokens"] is JsonValue i && i.TryGetValue<long>(out var input) && input >= 0 &&
                            result["usage"]?["output_tokens"] is JsonValue o && o.TryGetValue<long>(out var output) && output >= 0;
                        return;
                    }
                    if (status is not ("queued" or "in_progress")) throw new InvalidDataException("Unexpected retrieved response status.");
                    retrieval.NotBefore ??= utcNow() + TimeSpan.FromSeconds(Math.Min(10, Math.Pow(1.5, attempt.ReceiptRetrievals.Count - 1)));
                }
            }
            catch (Exception ex)
            {
                retrieval.FailurePhase = retrieval.Status is null ? "response_headers" : "response_body";
                var timedOut = ex is OperationCanceledException or TimeoutException;
                retrieval.Failure = ct.IsCancellationRequested ? "cancelled" : timedOut ? "timeout" : "retrieval failed";
                if (!ct.IsCancellationRequested && ex is not InvalidDataException && (timedOut || ex is HttpRequestException or IOException or JsonException))
                    throw CreateFailure("The provider receipt could not be retrieved completely.", (HttpStatusCode?)retrieval.Status,
                        new(attempt.ReceiptRetrievals.Count, false, ToMilliseconds(retrieval.ProviderRetryDelay?.Remaining(retrieval.ProviderRetryDelay.ObservedAtUtc)),
                            timedOut ? LLMProviderFailureKind.Timeout : LLMProviderFailureKind.Transport, null, retrieval.NotBefore, retrieval.FailurePhase,
                            retrieval.RequestId, retrieval.ProviderRequestIdHash));
                throw;
            }
            finally
            {
                retrieval.CompletedAtUtc = utcNow();
                if (retrieval.FailurePhase is not null || retrieval.NotBefore is not null)
                    logger.LogInformation("Receipt poll {RequestId} for generation {GenerationId}. StatusCode={StatusCode} Phase={Phase} RequestedDelayMs={RequestedDelayMs} NotBeforeUtc={NotBeforeUtc} ProviderRequestIdHash={ProviderRequestIdHash}",
                        retrieval.RequestId, attempt.Id, retrieval.Status, retrieval.FailurePhase, ToMilliseconds(retrieval.ProviderRetryDelay?.Remaining(retrieval.ProviderRetryDelay.ObservedAtUtc)), retrieval.NotBefore, retrieval.ProviderRequestIdHash);
                await save().ConfigureAwait(false);
            }
        }
        throw new HttpRequestException("The captured response receipt retrieval allowance is exhausted; no generation was replayed.");
    }

    public const string ProviderCorrelationHeader = "X-GnOuGo-Provider-Request-SHA256";

    public static string? HashProviderRequestId(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues(ProviderCorrelationHeader, out var hashes) &&
            hashes.FirstOrDefault() is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit)) return digest.ToLowerInvariant();
        foreach (var header in new[] { "x-request-id", "request-id", "apim-request-id", "X-GnOuGo-Request-Id" })
            if (response.Headers.TryGetValues(header, out var ids) && ids.FirstOrDefault() is { } id)
                return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        return null;
    }

    private static bool ConfirmedTransient(HttpStatusCode status, LLMHttpFailureClassification classification, TimeSpan? retryAfter)
    {
        if (classification.Kind is LLMProviderFailureKind.QuotaOrBilling or LLMProviderFailureKind.Authentication or
            LLMProviderFailureKind.Authorization or LLMProviderFailureKind.InvalidRequest or LLMProviderFailureKind.ModelUnavailable)
            return false;
        return status is HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout ||
            status == HttpStatusCode.TooManyRequests && (classification.SafeProviderCode == "rate_limit_exceeded" || retryAfter is not null);
    }

    private static bool IsTransientTransport(HttpRequestException failure)
        => failure.StatusCode is null && failure.InnerException is not System.Security.Authentication.AuthenticationException &&
            failure.HttpRequestError is HttpRequestError.Unknown or HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.HttpProtocolError or HttpRequestError.ResponseEnded;

    private static HttpResponseMessage Restore(LLMHttpAttempt attempt, int status)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(attempt.AssembledBody ?? attempt.Body ?? "", Encoding.UTF8) };
        if (attempt.AssembledBody is not null) response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        else if (MediaTypeHeaderValue.TryParse(attempt.ContentType, out var contentType)) response.Content.Headers.ContentType = contentType;
        if (attempt.ProviderRetryDelay is { } timing) response.Headers.TryAddWithoutValidation(timing.Header, timing.Value);
        else if (attempt.RetryAfter is not null) response.Headers.TryAddWithoutValidation("Retry-After", attempt.RetryAfter);
        return response;
    }

    internal static LLMHttpRetryMetadata? GetRetryMetadata(HttpResponseMessage response)
        => RetryMetadata.TryGetValue(response, out var metadata) ? metadata : null;

    internal static HttpRequestException CreateFailure(
        string safeMessage,
        HttpResponseMessage response,
        Exception? inner = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        return CreateFailure(safeMessage, response.StatusCode, GetRetryMetadata(response), inner);
    }

    internal static HttpRequestException CreateFailure(
        string safeMessage,
        HttpStatusCode? statusCode,
        LLMHttpRetryMetadata? retryMetadata,
        Exception? inner = null)
    {
        var exception = new HttpRequestException(safeMessage, inner, statusCode);
        if (retryMetadata != null)
            exception.Data[ExceptionRetryMetadataKey] = retryMetadata;
        return exception;
    }

    internal static LLMHttpRetryMetadata? GetRetryMetadata(Exception exception)
        => exception.Data[ExceptionRetryMetadataKey] as LLMHttpRetryMetadata;

    private static void SetRetryMetadata(HttpResponseMessage response, LLMHttpRetryMetadata metadata)
    {
        RetryMetadata.Remove(response);
        RetryMetadata.Add(response, metadata);
    }

    internal static bool IsRetryableStatus(HttpStatusCode statusCode)
        => statusCode is (HttpStatusCode)425
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static TimeSpan CalculateJitterDelay(
        LLMProviderRetryPolicyOptions retryPolicy,
        int completedAttempt,
        Func<TimeSpan, TimeSpan> jitter)
    {
        var multiplier = Math.Pow(2, Math.Max(0, completedAttempt - 1));
        var upperBoundMilliseconds = Math.Min(
            retryPolicy.MaxDelayMilliseconds,
            retryPolicy.BaseDelayMilliseconds * multiplier);
        var upperBound = TimeSpan.FromMilliseconds(upperBoundMilliseconds);
        var selected = jitter(upperBound);
        if (selected < TimeSpan.Zero)
            return TimeSpan.Zero;
        return selected > upperBound ? upperBound : selected;
    }

    private static int? ToMilliseconds(TimeSpan? delay)
        => delay is null
            ? null
            : (int)Math.Min(int.MaxValue, Math.Max(0, Math.Ceiling(delay.Value.TotalMilliseconds)));


}

internal sealed record LLMHttpRetryMetadata(
    int AttemptCount,
    bool RetryExhausted,
    int? RetryAfterMilliseconds,
    LLMProviderFailureKind? FailureKind,
    string? SafeProviderCode,
    DateTimeOffset? NotBeforeUtc = null,
    string? FailurePhase = null,
    string? PhysicalRequestId = null,
    string? ProviderRequestIdHash = null);
