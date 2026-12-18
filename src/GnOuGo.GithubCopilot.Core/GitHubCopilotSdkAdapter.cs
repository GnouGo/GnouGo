using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;

namespace GnOuGo.GithubCopilot.Core;

public sealed class GitHubCopilotSdkClientFactory : ICopilotSdkClientFactory
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly CopilotRequestHandler? _requestHandler;
    private readonly Func<CopilotRuntimeConfiguration, CopilotInferenceAdapter?>? _inferenceAdapters;

    public GitHubCopilotSdkClientFactory(ILoggerFactory? loggerFactory = null) : this(loggerFactory, null) { }

    public GitHubCopilotSdkClientFactory(ILoggerFactory? loggerFactory, CopilotRequestHandler? requestHandler)
        : this(loggerFactory, requestHandler, null) { }

    public GitHubCopilotSdkClientFactory(ILoggerFactory? loggerFactory, CopilotRequestHandler? requestHandler,
        Func<CopilotRuntimeConfiguration, CopilotInferenceAdapter?>? inferenceAdapters)
    {
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _requestHandler = requestHandler;
        _inferenceAdapters = inferenceAdapters;
    }

    public ICopilotSdkClient Create(CopilotRuntimeConfiguration configuration)
    {
        var adapter = _inferenceAdapters?.Invoke(configuration);
        if ((configuration.InferenceTransport is not null) != (adapter is not null))
            throw new InvalidOperationException("The captured inference transport requires its registered host adapter.");
        if ((configuration.ExecutionBounds is not null || configuration.LogicalInferenceBudget is not null || adapter is not null) && _requestHandler is not null and not CopilotInferenceProxyHandler)
            throw new InvalidOperationException("The configured inference handler does not support bounded dispatch.");
        var proxy = (_requestHandler as CopilotInferenceProxyHandler)?.ForClient();
        var options = new CopilotClientOptions
        {
            WorkingDirectory = configuration.WorkingDirectory,
            GitHubToken = string.IsNullOrWhiteSpace(configuration.GitHubToken) ? null : configuration.GitHubToken,
            UseLoggedInUser = configuration.UseLoggedInUser,
            Environment = configuration.Environment,
            RequestHandler = configuration.ExecutionBounds is { } bounds ? new CopilotBoundedInferenceHandler(bounds, proxy, adapter)
                : configuration.LogicalInferenceBudget is { } logical ? new CopilotLogicalInferenceHandler(logical, proxy, adapter)
                : adapter is not null ? new CopilotAdaptedInferenceHandler(adapter, proxy) : proxy ?? _requestHandler,
            LogLevel = ParseLogLevel(configuration.LogLevel),
            Telemetry = configuration.Telemetry is { } telemetry ? new TelemetryConfig
            {
                ExporterType = telemetry.ExporterType, OtlpEndpoint = telemetry.OtlpEndpoint,
                FilePath = telemetry.FilePath, SourceName = telemetry.SourceName, CaptureContent = telemetry.CaptureContent
            } : null,
            SessionFs = configuration.UseSessionFileSystem ? new SessionFsConfig
            {
                InitialWorkingDirectory = configuration.WorkingDirectory,
                SessionStatePath = CopilotTransientSessionState.Root,
                Conventions = OperatingSystem.IsWindows() ? SessionFsSetProviderConventions.Windows : SessionFsSetProviderConventions.Posix
            } : null,
            Logger = _loggerFactory.CreateLogger<GitHubCopilotSdkClient>()
        };
        return new GitHubCopilotSdkClient(
            new CopilotClient(options),
            configuration,
            _loggerFactory.CreateLogger<GitHubCopilotSdkClient>());
    }
    internal static CopilotLogLevel? ParseLogLevel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "warning" or "warn" => CopilotLogLevel.Warning,
        "none" => CopilotLogLevel.None, "error" => CopilotLogLevel.Error,
        "info" => CopilotLogLevel.Info, "debug" => CopilotLogLevel.Debug,
        "all" or "trace" => CopilotLogLevel.All, "default" => null,
        _ => throw new ArgumentException("Unsupported Copilot log level.", nameof(value))
    };

}

internal sealed class GitHubCopilotSdkClient : ICopilotSdkClient
{
    internal const string PermissionAllowOnceChoice = "Allow once";
    internal const string PermissionRefuseChoice = "Refuse";
    internal const string PermissionAllowForSessionChoice = "Allow similar operations for this task";
    internal const string PermissionAllowAllTaskChoice = "Allow all for this Copilot task";
    internal const string PermissionAllowAllWorkflowChoice = "Allow all for this workflow run";
    internal const string PermissionAllowAllFutureAgentChoice = "Allow all future runs for this agent";
    internal const string PermissionAllowAllTaskSandboxBypassChoice = "Allow all including sandbox bypass for this Copilot task";
    internal const string PermissionAllowAllWorkflowSandboxBypassChoice = "Allow all including sandbox bypass for this workflow run";
    internal const string PermissionAllowAllFutureAgentSandboxBypassChoice = "Allow all including sandbox bypass for future runs of this agent";
    internal const string PermissionConfirmFutureAgentChoice = "Confirm persistent approval";
    internal const string PermissionConfirmFutureAgentSandboxBypassChoice = "Confirm persistent sandbox-bypass approval";
    internal const string PermissionCancelFutureAgentChoice = "Cancel";

    private readonly CopilotClient _client;
    private readonly CopilotRuntimeConfiguration _configuration;
    private readonly ILogger _logger;
    private bool _started;

    public GitHubCopilotSdkClient(CopilotClient client, CopilotRuntimeConfiguration configuration, ILogger logger)
    {
        _client = client;
        _configuration = configuration;
        _logger = logger;
    }

    public string ConnectionState => _started ? "connected" : "disconnected";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _client.StartAsync(cancellationToken);
        _started = true;
    }

    public async Task<CopilotConnectivityResult> PingAsync(CancellationToken cancellationToken)
    {
        var result = await _client.PingAsync("gnougo", cancellationToken);
        return new CopilotConnectivityResult(result.Message, result.Timestamp.ToString("O"), result.ProtocolVersion?.ToString() ?? string.Empty);
    }

    public async Task<CopilotStatusResult> GetStatusAsync(CancellationToken cancellationToken)
    {
        var result = await _client.GetStatusAsync(cancellationToken);
        return new CopilotStatusResult(result.Version, result.ProtocolVersion.ToString(), ConnectionState);
    }

    public async Task<CopilotAuthResult> GetAuthStatusAsync(CancellationToken cancellationToken)
    {
        var result = await _client.GetAuthStatusAsync(cancellationToken);
        return new CopilotAuthResult(result.IsAuthenticated, result.AuthType, result.Host, result.Login, result.StatusMessage);
    }

    public async Task<IReadOnlyList<CopilotModelResult>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var result = await _client.ListModelsAsync(cancellationToken);
        return result.Select(static model => new CopilotModelResult(
            model.Id,
            model.Name,
            model.Capabilities?.Supports?.Vision == true,
            model.Capabilities?.Supports?.ReasoningEffort == true,
            model.SupportedReasoningEfforts?.ToArray() ?? [],
            model.DefaultReasoningEffort,
            model.Policy?.State)).ToArray();
    }

    public async Task<ICopilotSdkSession> CreateSessionAsync(CopilotSdkSessionConfiguration configuration, CancellationToken cancellationToken)
    {
        var config = BuildCreateConfig(configuration);
        var mandatory = await ReadManagedPolicyAsync(configuration, cancellationToken);
        var session = await _client.CreateSessionAsync(config, cancellationToken);
        return await ConfigureBoundedSessionAsync(session, configuration, mandatory, cancellationToken);
    }

    public async Task<CopilotSandboxReadiness> ReadSandboxReadinessAsync(CancellationToken cancellationToken)
    {
        var policy = await _client.Rpc.ManagedSettings.ReadAsync(cancellationToken);
        return CopilotSandboxPolicy.Read(policy.SettingsJson?.GetRawText(), policy.ErrorMessage);
    }

    private async Task<bool> ReadManagedPolicyAsync(CopilotSdkSessionConfiguration source, CancellationToken cancellationToken)
    {
        if (_configuration.ExecutionBounds is not { InspectsSandboxPolicy: true } bounds) return false;
        var readiness = await ReadSandboxReadinessAsync(cancellationToken);
        if (readiness == CopilotSandboxReadiness.Configured) return true;
        if (readiness == CopilotSandboxReadiness.NotConfigured &&
            !bounds.RequiresDeviceIsolation(_configuration.UseSessionFileSystem && source.FileSystem is not null)) return false;
        throw new CopilotSandboxRequiredException(readiness);
    }

    private async Task<ICopilotSdkSession> ConfigureBoundedSessionAsync(CopilotSession session, CopilotSdkSessionConfiguration configuration, bool mandatory, CancellationToken cancellationToken)
    {
        try
        {
            if (_configuration.ExecutionBounds is { } bounds)
            {
                await session.Rpc.Options.UpdateAsync(
                    availableTools: bounds.Tools.ToList(), enableHostGitOperations: false,
                    enableSkills: false, enableSessionStore: false, enableOnDemandInstructionDiscovery: false,
                    includedBuiltinAgents: [], skipCustomInstructions: true,
                    sandboxConfig: new SandboxConfig
                    {
                        Enabled = true, AddCurrentWorkingDirectory = true, AllowBypass = false,
                        Auth = new() { Gh = false, Git = false },
                        UserPolicy = new()
                        {
                            Filesystem = new() { ReadwritePaths = [_configuration.WorkingDirectory], DeniedPaths = bounds.DeniedPaths.ToList() },
                            Network = new() { AllowOutbound = false, AllowLocalNetwork = false }
                        }
                    }, cancellationToken: cancellationToken);
                if (bounds.InspectsSandboxPolicy)
                {
                    var enforcement = await session.Rpc.Sandbox.GetEnforcementStatusAsync(cancellationToken);
                    if (enforcement.Blocked) throw new CopilotSandboxRequiredException(CopilotSandboxReadiness.Unavailable);
                    if (mandatory) ValidateSandboxEnforcement(enforcement.Required, enforcement.Blocked);
                }
                await session.Rpc.Tools.InitializeAndValidateAsync(cancellationToken);
                var metadata = await session.Rpc.Tools.GetCurrentMetadataAsync(cancellationToken);
                bounds.SessionTools = (metadata.Tools ?? []).Select(tool => tool.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            }
            return new GitHubCopilotSdkSession(session, _configuration, configuration.FileSystem, configuration.SessionState);
        }
        catch { await session.DisposeAsync(); throw; }
    }

    internal static void ValidateSandboxEnforcement(bool required, bool blocked)
    {
        if (!required || blocked) throw new CopilotSandboxRequiredException(required
            ? CopilotSandboxReadiness.Unavailable : CopilotSandboxReadiness.NotConfigured);
    }

    public async Task<ICopilotSdkSession> ResumeSessionAsync(string sessionId, CopilotSdkSessionConfiguration configuration, CancellationToken cancellationToken)
    {
        var config = BuildResumeConfig(configuration);
        var mandatory = await ReadManagedPolicyAsync(configuration, cancellationToken);
        var session = await _client.ResumeSessionAsync(sessionId, config, cancellationToken);
        return await ConfigureBoundedSessionAsync(session, configuration, mandatory, cancellationToken);
    }

    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken)
        => _client.DeleteSessionAsync(sessionId, cancellationToken);

    public Task<string?> GetForegroundSessionIdAsync(CancellationToken cancellationToken)
        => _client.GetForegroundSessionIdAsync(cancellationToken);

    public Task SetForegroundSessionIdAsync(string sessionId, CancellationToken cancellationToken)
        => _client.SetForegroundSessionIdAsync(sessionId, cancellationToken);

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    internal SessionConfig BuildCreateConfig(CopilotSdkSessionConfiguration source)
    {
        var request = source.Request;
        var configuration = request.Configuration;
        if (source.FileSystem is not null)
            foreach (var directory in configuration.SkillDirectories ?? []) source.FileSystem.ValidateRead(directory);
        return new SessionConfig
        {
            SessionId = string.IsNullOrWhiteSpace(request.RequestedSessionId) ? null : request.RequestedSessionId,
            ClientName = "GnOuGo.GithubCopilot.Core",
            EnableManagedSettings = configuration.ExecutionBounds?.InspectsSandboxPolicy == true ? true : null,
            // Runtime 1.0.88 resolves device policy with this flag after ManagedSettings.ReadAsync.
            // Keep authentication on the client: a per-session token conflicts with BYOK providers.
            ManagedSettings = configuration.ExecutionBounds?.InspectsSandboxPolicy == true
                ? new() { Permissions = new() { DisableBypassPermissionsMode = DisableBypassPermissionsModes.Disable } } : null,
            Model = source.Provider?.Model ?? configuration.Model,
            ReasoningEffort = NormalizeNullable(configuration.ReasoningEffort),
            Provider = source.Provider?.Provider,
            WorkingDirectory = configuration.WorkingDirectory,
            Streaming = request.Streaming,
            SystemMessage = BuildSystemMessage(configuration.SystemMessage),
            AvailableTools = configuration.AvailableTools?.ToArray(),
            ExcludedTools = source.FileSystem is null ? configuration.ExcludedTools?.ToArray()
                : CopilotProjectFileTool.ExcludedTools(configuration),
            Tools = request.PermissionMode == CopilotPermissionMode.Deny ? null : BuildTools(source, configuration),
            McpServers = configuration.McpServers?.ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal),
            SkillDirectories = configuration.SkillDirectories?.ToArray(),
            DisabledSkills = configuration.DisabledSkills?.ToArray(),
            EnableConfigDiscovery = configuration.EnableConfigDiscovery,
            SkipEmbeddingRetrieval = true,
            CreateSessionFsProvider = configuration.UseSessionFileSystem
                ? _ => new GitHubCopilotSessionFsAdapter(source.FileSystem ?? throw new InvalidOperationException("A session filesystem is required."), source.SessionState ?? throw new InvalidOperationException("Session state is required.")) : null,
            Hooks = BuildAuditHooks(_logger, source.FileSystem, configuration.ExecutionBounds, configuration.LogicalInferenceBudget, source.SessionState),
            OnPermissionRequest = BuildPermissionHandler(source),
            OnUserInputRequest = BuildUserInputHandler(source),
            OnElicitationRequest = BuildElicitationHandler(source)
        };
    }

    internal ResumeSessionConfig BuildResumeConfig(CopilotSdkSessionConfiguration source)
    {
        var create = BuildCreateConfig(source);
        return new ResumeSessionConfig
        {
            ClientName = create.ClientName,
            EnableManagedSettings = create.EnableManagedSettings,
            ManagedSettings = create.ManagedSettings,
            Model = create.Model,
            ReasoningEffort = create.ReasoningEffort,
            Provider = create.Provider,
            WorkingDirectory = create.WorkingDirectory,
            Streaming = create.Streaming,
            SystemMessage = create.SystemMessage,
            AvailableTools = create.AvailableTools,
            ExcludedTools = create.ExcludedTools,
            Tools = create.Tools,
            McpServers = create.McpServers,
            SkillDirectories = create.SkillDirectories,
            DisabledSkills = create.DisabledSkills,
            EnableConfigDiscovery = create.EnableConfigDiscovery,
            SkipEmbeddingRetrieval = true,
            OnPermissionRequest = create.OnPermissionRequest,
            OnUserInputRequest = create.OnUserInputRequest,
            OnElicitationRequest = create.OnElicitationRequest,
            Hooks = create.Hooks,
            CreateSessionFsProvider = create.CreateSessionFsProvider,
            ContinuePendingWork = false
        };
    }

    private static SystemMessageConfig? BuildSystemMessage(string? content)
        => string.IsNullOrWhiteSpace(content)
            ? null
            : new SystemMessageConfig { Mode = SystemMessageMode.Append, Content = content.Trim() };

    private static ICollection<Microsoft.Extensions.AI.AIFunctionDeclaration>? BuildTools(CopilotSdkSessionConfiguration source, CopilotRuntimeConfiguration configuration)
    {
        var tools = source.FileSystem is null ? [] : CopilotProjectFileTool.Create(source.FileSystem, configuration.ExecutionBounds, source.SessionState).ToList();
        if (configuration.ExecutionBounds is { } bounds)
            tools.AddRange(configuration.HostTools.Select(tool => new CopilotHostFunction(tool, bounds)));
        return tools.Count == 0 ? null : tools;
    }

    private static SessionHooks BuildAuditHooks(ILogger logger, ICopilotFileAccessPolicy? filePolicy, CopilotExecutionBounds? bounds = null, CopilotInferenceBudget? logical = null, CopilotTransientSessionState? state = null)
        => new()
        {
            OnPreToolUse = async (input, invocation) =>
            {
                logger.LogDebug("Copilot hook pre-tool-use: {ToolName}", input.ToolName);
                if (logical is { AdmitsTools: false })
                    return new() { PermissionDecision = "deny", PermissionDecisionReason = "The logical operation is stopped or its deadline elapsed." };
                if (ValidateFileTool(input, filePolicy, state, bounds) is { } rejection)
                {
                    if (bounds?.AdaptiveActions is { } journal)
                        await journal.RecordDeniedReadAsync(bounds, invocation.SessionId, input.ToolCallId, input.ToolName, input.ToolArgs);
                    return rejection;
                }
                if (bounds?.AdaptiveActions is { } actions)
                {
                    var finding = await actions.AdmitAsync(bounds, invocation.SessionId, input.ToolCallId, input.ToolName, input.ToolArgs, input.WorkingDirectory);
                    if (finding is not null) return new() { PermissionDecision = "deny", PermissionDecisionReason = finding };
                }
                else if (bounds is not null && !bounds.TryAdmitSdkTool(input.ToolName))
                    return new() { PermissionDecision = "deny", PermissionDecisionReason = "The operation exceeds the approved task scope or deadline." };
                return null;
            },
            OnPostToolUse = async (input, invocation) =>
            {
                if (bounds?.AdaptiveActions is { } actions)
                    await actions.CompleteAsync(bounds, invocation.SessionId, input.ToolCallId, input.ToolName, input.ToolResult, true);
                else bounds?.CompleteSdkTool(input.ToolName);
                logger.LogDebug("Copilot hook post-tool-use: {ToolName}", input.ToolName);
                return logical?.TakeToolBudgetUpdate() is { } update ? new PostToolUseHookOutput { AdditionalContext = update } : null;
            },
            OnPostToolUseFailure = async (input, invocation) =>
            {
                if (bounds?.AdaptiveActions is { } actions)
                    await actions.CompleteAsync(bounds, invocation.SessionId, input.ToolCallId, input.ToolName, input.Error, false);
                else bounds?.CompleteSdkTool(input.ToolName);
                logger.LogWarning("Copilot hook tool-failure: {ToolName}", input.ToolName);
                return logical?.TakeToolBudgetUpdate() is { } update ? new PostToolUseFailureHookOutput { AdditionalContext = update } : null;
            },
            OnUserPromptSubmitted = (input, _) =>
            {
                logger.LogDebug("Copilot hook user-prompt-submitted.");
                return Task.FromResult<UserPromptSubmittedHookOutput?>(null);
            },
            OnSessionStart = (input, _) =>
            {
                logger.LogDebug("Copilot hook session-start: {Source}", input.Source);
                return Task.FromResult<SessionStartHookOutput?>(null);
            },
            OnSessionEnd = (input, _) =>
            {
                logger.LogDebug("Copilot hook session-end: {Reason}", input.Reason);
                return Task.FromResult<SessionEndHookOutput?>(null);
            },
            OnErrorOccurred = (input, _) =>
            {
                logger.LogWarning("Copilot hook error-occurred: {ErrorContext}", input.ErrorContext);
                return Task.FromResult<ErrorOccurredHookOutput?>(null);
            }
        };

    internal static Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> BuildPermissionHandler(CopilotSdkSessionConfiguration source)
    {
        Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> handler = source.Request.PermissionMode switch
        {
            CopilotPermissionMode.ApproveAll when source.Request.Configuration.EnableApproveAll => PermissionHandler.ApproveAll,
            CopilotPermissionMode.Deny => static (_, _) => Task.FromResult(PermissionDecision.Reject("The host permission policy denies tool execution.")),
            CopilotPermissionMode.AutoApproveAllowlist => (request, _) => Task.FromResult(IsAllowlisted(request, source.Request.Configuration.PermissionAllowlist)
                ? PermissionDecision.ApproveOnce() : PermissionDecision.Reject("The requested operation is outside the read-only allowlist.")),
            CopilotPermissionMode.Interactive => BuildInteractivePermissionHandler(source),
            _ => static (_, _) => Task.FromResult(PermissionDecision.UserNotAvailable())
        };
        return async (request, invocation) =>
        {
            if (source.Request.Configuration.LogicalInferenceBudget is { AdmitsTools: false })
                return PermissionDecision.Reject("The logical operation no longer admits tool execution.");
            if (source.Request.Configuration.ExecutionBounds is not null && RequestsSandboxBypass(request))
                return PermissionDecision.Reject("Bounded tasks cannot expand their approved sandbox scope.");
            if (ValidateFilePermission(request, source.FileSystem, source.SessionState) is { } rejection) return rejection;
            var permissions = source.Request.Configuration.LogicalPermissions;
            if (permissions is not null && await permissions.IsDeniedAsync(request))
                return PermissionDecision.Reject("This operation was refused during the logical task.");
            var decision = await handler(request, invocation);
            if (permissions is not null && decision is PermissionDecisionReject) await permissions.DenyAsync(request);
            return decision;
        };
    }

    internal static PermissionDecision? ValidateFilePermission(PermissionRequest request, ICopilotFileAccessPolicy? policy, CopilotTransientSessionState? state = null)
    {
        try
        {
            if (state is not null && request is PermissionRequestShell shell) ValidateVirtualShellAccess(shell.FullCommandText);
            if (request is PermissionRequestRead read)
            {
                if (CopilotTransientSessionState.Contains(read.Path)) (state ?? throw new UnauthorizedAccessException("No session output store.")).ValidateOutputRead(read.Path);
                else policy?.ValidateRead(read.Path);
            }
            if (request is PermissionRequestWrite write) policy?.ValidateWrite(write.FileName, write.NewFileContents);
            if (policy is not null && request is PermissionRequestCustomTool tool && CopilotProjectFileTool.IsProjectTool(tool.ToolName))
                CopilotProjectFileTool.Validate(tool.ToolName, CopilotProjectFileTool.Arguments(tool.Args), policy, state);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException)
        { return PermissionDecision.Reject("The host filesystem policy denies this operation: " + ex.Message); }
    }

    internal static PreToolUseHookOutput? ValidateFileTool(PreToolUseHookInput input, ICopilotFileAccessPolicy? policy, CopilotTransientSessionState? state = null,
        CopilotExecutionBounds? bounds = null)
    {
        if (policy is null) return null;
        try
        {
            if (state is not null && input.ToolName is "bash" or "powershell")
            {
                var shell = CopilotProjectFileTool.Arguments(input.ToolArgs);
                if (shell.ValueKind == System.Text.Json.JsonValueKind.Object && shell.TryGetProperty("command", out var command) && command.ValueKind == System.Text.Json.JsonValueKind.String)
                    ValidateVirtualShellAccess(command.GetString());
            }
            if (CopilotProjectFileTool.IsProjectTool(input.ToolName))
            {
                CopilotProjectFileTool.Validate(input.ToolName, CopilotProjectFileTool.Arguments(input.ToolArgs), policy, state);
                return null;
            }
            if (input.ToolName is "view" or "rg")
            {
                var native = CopilotProjectFileTool.Arguments(input.ToolArgs);
                var nativePath = CopilotProjectFileTool.RequiredString(native, "path");
                if (native.EnumerateObject().Any(p => p.Name != "path" &&
                    p.Name != (input.ToolName == "view" ? "view_range" : "pattern")))
                    throw new UnauthorizedAccessException("Native reads accept a single file with a range or search pattern.");
                if (input.ToolName == "rg") _ = CopilotProjectFileTool.RequiredString(native, "pattern");
                if (input.ToolName == "view" && bounds?.Tools.Contains("view") == true && state is not null &&
                    input.ToolCallId is { Length: > 0 } id && policy.IsReadableNativeDirectory(nativePath))
                    bounds.RecordDirectoryView(id);
                else policy.ValidateNativeFileRead(nativePath);
                return null;
            }
            var write = input.ToolName is "edit" or "edit_file" or "create" or "create_file" or "str_replace_editor" or "apply_patch";
            var read = input.ToolName is "view" or "read_file" or "glob" or "grep";
            if (!write && !read) return null;
            var args = input.ToolArgs is System.Text.Json.JsonElement element ? element
                : System.Text.Json.JsonSerializer.SerializeToElement(input.ToolArgs, CopilotCoreJsonContext.Default.Object);
            if (input.ToolName == "apply_patch")
            {
                if (state is null || bounds?.Tools.Contains("apply_patch") != true || !bounds.Tools.Contains("project_write"))
                    throw new UnauthorizedAccessException("Native patches require an approved session filesystem write.");
                foreach (var target in CopilotProjectFileTool.PatchTargets(args)) policy.ValidateWrite(target);
                return null;
            }
            if (args.ValueKind != System.Text.Json.JsonValueKind.Object) throw new UnauthorizedAccessException("File tool arguments must declare a path.");
            string? path = null;
            foreach (var key in new[] { "path", "file_path", "filePath", "file", "filename" })
                if (args.TryGetProperty(key, out var item) && item.ValueKind == System.Text.Json.JsonValueKind.String) { path = item.GetString(); break; }
            if (string.IsNullOrWhiteSpace(path)) path = read ? input.WorkingDirectory : throw new UnauthorizedAccessException("File writes require an explicit path.");
            if (write) policy.ValidateWrite(path); else policy.ValidateRead(path);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException)
        { return new PreToolUseHookOutput { PermissionDecision = "deny", PermissionDecisionReason = "Host filesystem policy: " + ex.Message }; }
    }

    private static void ValidateVirtualShellAccess(string? command)
    {
        if (command?.Replace('\\', '/').Contains(CopilotTransientSessionState.Root, StringComparison.Ordinal) == true)
            throw new UnauthorizedAccessException("SDK output logs are virtual, not host shell paths. Use project_read with the exact published outputFilePath, offset and maxCharacters (at most 16384). Do not rerun a completed command to retrieve its output.");
    }

    private static Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> BuildInteractivePermissionHandler(
        CopilotSdkSessionConfiguration source)
    {
        var taskState = new InteractivePermissionTaskState();
        return async (request, invocation) => await RequestInteractivePermissionAsync(request, source, taskState, invocation.SessionId);
    }

    private static Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>>? BuildUserInputHandler(CopilotSdkSessionConfiguration source)
    {
        if (source.HumanInputProvider is null)
            return null;

        return async (request, _) =>
        {
            var response = await source.HumanInputProvider.RequestAsync(
                new CopilotHumanInputRequest(
                    source.Request.Context,
                    "user_input",
                    request.Question,
                    request.Choices?.ToArray() ?? [],
                    request.AllowFreeform ?? true),
                CancellationToken.None);
            return new UserInputResponse
            {
                Answer = response.Accepted ? response.Answer ?? string.Empty : string.Empty,
                WasFreeform = response.WasFreeform
            };
        };
    }

    private static Func<ElicitationContext, Task<ElicitationResult>>? BuildElicitationHandler(CopilotSdkSessionConfiguration source)
    {
        if (source.HumanInputProvider is null)
            return null;

        return async context =>
        {
            var schema = context.RequestedSchema is null
                ? (System.Text.Json.JsonElement?)null
                : System.Text.Json.JsonSerializer.SerializeToElement(context.RequestedSchema, CopilotCoreJsonContext.Default.ElicitationSchema);
            var response = await source.HumanInputProvider.RequestAsync(
                new CopilotHumanInputRequest(
                    source.Request.Context,
                    "elicitation",
                    context.Message,
                    [],
                    true,
                    context.ElicitationSource,
                    schema),
                CancellationToken.None);
            return new ElicitationResult
            {
                Action = response.Accepted ? UIElicitationResponseAction.Accept : UIElicitationResponseAction.Decline,
                Content = response.Accepted && response.Content is { } content
                    ? System.Text.Json.JsonSerializer.Deserialize(content.GetRawText(), CopilotCoreJsonContext.Default.DictionaryStringObject)
                    : null
            };
        };
    }

    private static async Task<CopilotProjectReadPermission?> ProjectReadAsync(PermissionRequest request, CopilotSdkSessionConfiguration source, string? sessionId)
    {
        if (source.Request.Configuration.ExecutionBounds is not { } bounds) return null;
        if (request is PermissionRequestCustomTool { ToolName: "project_read" or "project_list" or "project_stat" } custom &&
            bounds.Tools.Contains(custom.ToolName))
            return new(custom.ToolName, CopilotProjectFileTool.RequiredString(CopilotProjectFileTool.Arguments(custom.Args), "path"));
        if (request is PermissionRequestRead { ManagedApprovalRequired: not true, SandboxPathGrant: null } read &&
            source.FileSystem is not null && bounds.AdaptiveActions is { } actions &&
            await actions.NativeFileTargetsAsync(sessionId, read.ToolCallId, "view", read.Path) is not null)
            return new("view", read.Path);
        return null;
    }

    private static async Task<CopilotProjectWritePermission?> ProjectWriteAsync(PermissionRequest request, CopilotSdkSessionConfiguration source, string? sessionId)
    {
        if (source.FileSystem is null || source.Request.Configuration.ExecutionBounds is not { } bounds || !bounds.Tools.Contains("project_write")) return null;
        if (request is PermissionRequestCustomTool { ToolName: "project_write" or "project_append" } custom && bounds.Tools.Contains(custom.ToolName))
            return new(custom.ToolName, [CopilotProjectFileTool.RequiredString(CopilotProjectFileTool.Arguments(custom.Args), "path")]);
        if (request is PermissionRequestWrite { ManagedApprovalRequired: not true, SandboxPathGrant: null } write &&
            bounds.AdaptiveActions is { } actions && await actions.NativeFileTargetsAsync(sessionId, write.ToolCallId, "apply_patch", write.FileName) is { } paths)
            return new("apply_patch", paths);
        return null;
    }

    internal static async Task<PermissionDecision> RequestInteractivePermissionAsync(
        PermissionRequest request,
        CopilotSdkSessionConfiguration source,
        InteractivePermissionTaskState taskState, string? sessionId = null)
    {
        if (ValidateFilePermission(request, source.FileSystem, source.SessionState) is { } denied) return denied;
        if (source.HumanInputProvider is null)
            return PermissionDecision.UserNotAvailable();

        var sandboxBypass = RequestsSandboxBypass(request);
        var operationKind = DescribePermissionKind(request);
        var details = DescribePermission(request);
        var safeDetails = RedactPermissionDetails(details);
        ReportPermission(source, "permission.requested", "thinking", $"Copilot requested permission for {safeDetails}", operationKind, null, automatic: false, sandboxBypass);

        if (taskState.AllowAll && (!sandboxBypass || taskState.AllowSandboxBypass))
        {
            ReportPermission(source, "permission.auto_approved", "info", $"Auto-approved {safeDetails} using the current-task grant.", operationKind, CopilotPermissionGrantScope.CurrentTask, automatic: true, sandboxBypass);
            return PermissionDecision.ApproveOnce();
        }

        try
        {
            var reusable = !source.Request.Configuration.EnableApproveAll
                ? null
                : sandboxBypass
                ? source.Request.Configuration.EnableSandboxBypassGrants
                  && source.PermissionGrantStore is ICopilotSandboxBypassPermissionGrantStore bypassLookupStore
                    ? await bypassLookupStore.FindReusableSandboxBypassGrantAsync(source.Request.Context, CancellationToken.None)
                    : null
                : source.PermissionGrantStore is not null
                    ? await source.PermissionGrantStore.FindReusableGrantAsync(source.Request.Context, CancellationToken.None)
                    : null;
            if (reusable is not null && (!sandboxBypass || reusable.AllowSandboxBypass))
            {
                ReportPermission(source, "permission.auto_approved", "info", $"Auto-approved {safeDetails} using the {FormatGrantScope(reusable.Scope)} grant.", operationKind, reusable.Scope, automatic: true, sandboxBypass);
                return PermissionDecision.ApproveOnce();
            }
        }
        catch (Exception ex)
        {
            ReportPermission(source, "permission.grant_lookup_failed", "warning", $"Could not load a reusable Copilot permission grant; explicit approval is required. {ex.GetType().Name}", operationKind, null, automatic: false, sandboxBypass);
        }

        var hasSessionApproval = TryBuildSessionApproval(request, out var sessionApproval, out var sessionScope);
        var choices = new List<string> { PermissionAllowOnceChoice };
        if (!sandboxBypass && hasSessionApproval)
            choices.Add(PermissionAllowForSessionChoice);
        if (!sandboxBypass && source.Request.Configuration.EnableApproveAll)
        {
            choices.Add(PermissionAllowAllTaskChoice);
            if (source.PermissionGrantStore is not null && !string.IsNullOrWhiteSpace(source.Request.Context.ExecutionId))
                choices.Add(PermissionAllowAllWorkflowChoice);
            if (source.PermissionGrantStore is not null && !string.IsNullOrWhiteSpace(source.Request.Context.AgentId))
                choices.Add(PermissionAllowAllFutureAgentChoice);
        }
        else if (sandboxBypass
                 && source.Request.Configuration.EnableApproveAll
                 && source.Request.Configuration.EnableSandboxBypassGrants)
        {
            choices.Add(PermissionAllowAllTaskSandboxBypassChoice);
            if (source.PermissionGrantStore is ICopilotSandboxBypassPermissionGrantStore
                && !string.IsNullOrWhiteSpace(source.Request.Context.ExecutionId))
            {
                choices.Add(PermissionAllowAllWorkflowSandboxBypassChoice);
            }
            if (source.PermissionGrantStore is ICopilotSandboxBypassPermissionGrantStore
                && !string.IsNullOrWhiteSpace(source.Request.Context.AgentId))
            {
                choices.Add(PermissionAllowAllFutureAgentSandboxBypassChoice);
            }
        }
        choices.Add(PermissionRefuseChoice);

        if (!string.IsNullOrWhiteSpace(sessionScope))
            details += $"\n\nIf allowed for this session: {sessionScope}";
        if (source.Request.Configuration.EnableApproveAll && !sandboxBypass)
            details += "\n\nBroad approvals never include sandbox-bypass requests. Every automatically approved operation remains visible in workflow activity.";
        if (sandboxBypass && source.Request.Configuration.EnableApproveAll && source.Request.Configuration.EnableSandboxBypassGrants)
            details += "\n\nA scoped sandbox-bypass approval includes ordinary and bypass operations. Every automatically approved operation remains visible in workflow activity.";

        var response = await source.HumanInputProvider.RequestAsync(
            new CopilotHumanInputRequest(
                source.Request.Context,
                "permission",
                "Allow this Copilot operation?",
                choices,
                false,
                details)
            {
                RequestedHostTool = !sandboxBypass && source.Request.Configuration.ExecutionBounds is not null &&
                    request is PermissionRequestCustomTool tool && source.Request.Configuration.HostTools.Any(t => t.Name == tool.ToolName)
                    ? tool.ToolName : null,
                ProjectRead = !sandboxBypass ? await ProjectReadAsync(request, source, sessionId) : null,
                ProjectWrite = !sandboxBypass ? await ProjectWriteAsync(request, source, sessionId) : null
            },
            CancellationToken.None);

        if (!response.Accepted
            || string.Equals(response.Answer, PermissionRefuseChoice, StringComparison.OrdinalIgnoreCase))
        {
            ReportPermission(source, "permission.refused", "warning", $"Refused {safeDetails}.", operationKind, null, automatic: false, sandboxBypass);
            return PermissionDecision.Reject("The user refused the operation.");
        }

        if (string.Equals(response.Answer, PermissionAllowOnceChoice, StringComparison.OrdinalIgnoreCase))
        {
            ReportPermission(source, "permission.granted", "info", $"Allowed once: {safeDetails}.", operationKind, null, automatic: false, sandboxBypass);
            return PermissionDecision.ApproveOnce();
        }

        if (sessionApproval is not null
            && string.Equals(response.Answer, PermissionAllowForSessionChoice, StringComparison.OrdinalIgnoreCase))
        {
            ReportPermission(source, "permission.granted", "info", $"Allowed similar operations for this task: {safeDetails}.", operationKind, CopilotPermissionGrantScope.CurrentTask, automatic: false, sandboxBypass);
            return sessionApproval;
        }

        if (!sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && string.Equals(response.Answer, PermissionAllowAllTaskChoice, StringComparison.OrdinalIgnoreCase))
        {
            taskState.AllowAll = true;
            ReportPermission(source, "permission.granted", "warning", $"Allowed all non-bypass operations for this Copilot task, beginning with {safeDetails}.", operationKind, CopilotPermissionGrantScope.CurrentTask, automatic: false, sandboxBypass);
            return PermissionDecision.ApproveOnce();
        }

        if (!sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && source.PermissionGrantStore is not null
            && string.Equals(response.Answer, PermissionAllowAllWorkflowChoice, StringComparison.OrdinalIgnoreCase))
        {
            var grant = await source.PermissionGrantStore.GrantWorkflowRunAsync(source.Request.Context, CancellationToken.None);
            ReportPermission(source, "permission.granted", "warning", $"Allowed all non-bypass operations for this workflow run, beginning with {safeDetails}.", operationKind, grant.Scope, automatic: false, sandboxBypass);
            return PermissionDecision.ApproveOnce();
        }

        if (!sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && source.PermissionGrantStore is not null
            && string.Equals(response.Answer, PermissionAllowAllFutureAgentChoice, StringComparison.OrdinalIgnoreCase))
        {
            var confirmation = await source.HumanInputProvider.RequestAsync(
                new CopilotHumanInputRequest(
                    source.Request.Context,
                    "permission_persistence_confirmation",
                    "Persist broad Copilot approval for this agent?",
                    [PermissionConfirmFutureAgentChoice, PermissionCancelFutureAgentChoice],
                    false,
                    $"Agent: {source.Request.Context.AgentName ?? source.Request.Context.AgentId}\nTenant: {source.Request.Context.TenantId}\nThis survives restarts until revoked. Sandbox-bypass requests will still require approval."),
                CancellationToken.None);
            if (!confirmation.Accepted
                || !string.Equals(confirmation.Answer, PermissionConfirmFutureAgentChoice, StringComparison.OrdinalIgnoreCase))
            {
                ReportPermission(source, "permission.refused", "warning", "Persistent Copilot approval was cancelled; the pending operation was refused.", operationKind, CopilotPermissionGrantScope.FutureAgentRuns, automatic: false, sandboxBypass);
                return PermissionDecision.Reject("The user cancelled persistent approval.");
            }

            var grant = await source.PermissionGrantStore.GrantFutureAgentRunsAsync(source.Request.Context, CancellationToken.None);
            ReportPermission(source, "permission.granted", "warning", $"Persisted broad approval for future runs of agent '{grant.AgentName ?? grant.AgentId}', beginning with {safeDetails}.", operationKind, grant.Scope, automatic: false, sandboxBypass);
            return PermissionDecision.ApproveOnce();
        }

        if (sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && source.Request.Configuration.EnableSandboxBypassGrants
            && string.Equals(response.Answer, PermissionAllowAllTaskSandboxBypassChoice, StringComparison.OrdinalIgnoreCase))
        {
            taskState.AllowAll = true;
            taskState.AllowSandboxBypass = true;
            ReportPermission(source, "permission.granted", "warning", $"Allowed all operations including sandbox bypass for this Copilot task, beginning with {safeDetails}.", operationKind, CopilotPermissionGrantScope.CurrentTask, automatic: false, sandboxBypass: true);
            return PermissionDecision.ApproveOnce();
        }

        if (sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && source.Request.Configuration.EnableSandboxBypassGrants
            && source.PermissionGrantStore is ICopilotSandboxBypassPermissionGrantStore bypassStore
            && string.Equals(response.Answer, PermissionAllowAllWorkflowSandboxBypassChoice, StringComparison.OrdinalIgnoreCase))
        {
            var grant = await bypassStore.GrantWorkflowRunWithSandboxBypassAsync(source.Request.Context, CancellationToken.None);
            ReportPermission(source, "permission.granted", "warning", $"Allowed all operations including sandbox bypass for this workflow run, beginning with {safeDetails}.", operationKind, grant.Scope, automatic: false, sandboxBypass: true);
            return PermissionDecision.ApproveOnce();
        }

        if (sandboxBypass
            && source.Request.Configuration.EnableApproveAll
            && source.Request.Configuration.EnableSandboxBypassGrants
            && source.PermissionGrantStore is ICopilotSandboxBypassPermissionGrantStore persistentBypassStore
            && string.Equals(response.Answer, PermissionAllowAllFutureAgentSandboxBypassChoice, StringComparison.OrdinalIgnoreCase))
        {
            var confirmation = await source.HumanInputProvider.RequestAsync(
                new CopilotHumanInputRequest(
                    source.Request.Context,
                    "permission_persistence_confirmation",
                    "Persist broad Copilot sandbox-bypass approval for this agent?",
                    [PermissionConfirmFutureAgentSandboxBypassChoice, PermissionCancelFutureAgentChoice],
                    false,
                    $"Agent: {source.Request.Context.AgentName ?? source.Request.Context.AgentId}\nTenant: {source.Request.Context.TenantId}\nThis permits ordinary and sandbox-bypass operations, survives restarts, and remains active until revoked. Sandbox bypass can access resources outside normal isolation and is high risk."),
                CancellationToken.None);
            if (!confirmation.Accepted
                || !string.Equals(confirmation.Answer, PermissionConfirmFutureAgentSandboxBypassChoice, StringComparison.OrdinalIgnoreCase))
            {
                ReportPermission(source, "permission.refused", "warning", "Persistent Copilot sandbox-bypass approval was cancelled; the pending operation was refused.", operationKind, CopilotPermissionGrantScope.FutureAgentRuns, automatic: false, sandboxBypass: true);
                return PermissionDecision.Reject("The user cancelled persistent sandbox-bypass approval.");
            }

            var grant = await persistentBypassStore.GrantFutureAgentRunsWithSandboxBypassAsync(source.Request.Context, CancellationToken.None);
            ReportPermission(source, "permission.granted", "warning", $"Persisted broad approval including sandbox bypass for future runs of agent '{grant.AgentName ?? grant.AgentId}', beginning with {safeDetails}.", operationKind, grant.Scope, automatic: false, sandboxBypass: true);
            return PermissionDecision.ApproveOnce();
        }

        ReportPermission(source, "permission.refused", "warning", "The Copilot permission response was not recognized and was rejected.", operationKind, null, automatic: false, sandboxBypass);
        return PermissionDecision.Reject("The permission response was not recognized.");
    }

    private static bool RequestsSandboxBypass(PermissionRequest request)
        => request switch
        {
            PermissionRequestRead read => read.RequestSandboxBypass == true,
            PermissionRequestWrite write => write.RequestSandboxBypass == true,
            PermissionRequestShell shell => shell.RequestSandboxBypass == true,
            PermissionRequestUrl url => url.RequestSandboxBypass == true,
            _ => false
        };

    private static string DescribePermissionKind(PermissionRequest request)
        => request switch
        {
            PermissionRequestRead => "filesystem_read",
            PermissionRequestWrite => "filesystem_write",
            PermissionRequestShell => "shell",
            PermissionRequestMcp => "mcp_tool",
            PermissionRequestUrl => "url",
            PermissionRequestCustomTool => "custom_tool",
            _ => request.Kind ?? "unknown"
        };

    private static string FormatGrantScope(CopilotPermissionGrantScope scope)
        => scope switch
        {
            CopilotPermissionGrantScope.CurrentTask => "current-task",
            CopilotPermissionGrantScope.WorkflowRun => "workflow-run",
            CopilotPermissionGrantScope.FutureAgentRuns => "future-agent-runs",
            _ => scope.ToString()
        };

    private static void ReportPermission(
        CopilotSdkSessionConfiguration source,
        string kind,
        string level,
        string message,
        string operationKind,
        CopilotPermissionGrantScope? scope,
        bool automatic,
        bool sandboxBypass = false)
    {
        try
        {
            source.PermissionEventSink?.Report(new CopilotPermissionEvent(
                kind,
                level,
                message.Length <= 1200 ? message : message[..1200] + "...",
                operationKind,
                scope,
                source.Request.Context,
                automatic)
            {
                SandboxBypass = sandboxBypass
            });
        }
        catch
        {
            // Observability must never change the permission decision.
        }
    }

    private static string RedactPermissionDetails(string details)
    {
        var redacted = Regex.Replace(
            details,
            @"(?i)\b(authorization|api[_-]?key|password|secret|token)\s*[:=]\s*(?:bearer\s+)?[^\s;]+",
            "$1=<redacted>",
            RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
        redacted = redacted.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return redacted.Length <= 800 ? redacted : redacted[..800] + "...";
    }

    internal sealed class InteractivePermissionTaskState
    {
        public bool AllowAll { get; set; }
        public bool AllowSandboxBypass { get; set; }
    }

    internal static PermissionDecision ResolveInteractivePermissionResponse(
        CopilotHumanInputResponse response,
        PermissionDecision? sessionApproval)
    {
        if (!response.Accepted
            || string.Equals(response.Answer, PermissionRefuseChoice, StringComparison.OrdinalIgnoreCase))
        {
            return PermissionDecision.Reject("The user refused the operation.");
        }

        if (string.Equals(response.Answer, PermissionAllowOnceChoice, StringComparison.OrdinalIgnoreCase))
            return PermissionDecision.ApproveOnce();

        if (sessionApproval is not null
            && string.Equals(response.Answer, PermissionAllowForSessionChoice, StringComparison.OrdinalIgnoreCase))
        {
            return sessionApproval;
        }

        return PermissionDecision.Reject("The permission response was not recognized.");
    }

    internal static bool TryBuildSessionApproval(
        PermissionRequest request,
        out PermissionDecision? decision,
        out string? scopeDescription)
    {
        PermissionDecisionApproveForSessionApproval? approval = null;
        string? domain = null;

        switch (request)
        {
            case PermissionRequestShell shell
                when shell.CanOfferSessionApproval == true
                     && shell.Commands?.Select(static command => command.Identifier)
                         .Where(static identifier => !string.IsNullOrWhiteSpace(identifier))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .ToArray() is { Length: > 0 } commandIdentifiers:
                approval = new PermissionDecisionApproveForSessionApprovalCommands
                {
                    CommandIdentifiers = commandIdentifiers
                };
                scopeDescription = $"commands identified as {string.Join(", ", commandIdentifiers)} until this Copilot session ends.";
                break;

            case PermissionRequestWrite write when write.CanOfferSessionApproval == true:
                approval = new PermissionDecisionApproveForSessionApprovalWrite();
                scopeDescription = "filesystem write operations until this Copilot session ends.";
                break;

            case PermissionRequestRead:
                approval = new PermissionDecisionApproveForSessionApprovalRead();
                scopeDescription = "filesystem read operations until this Copilot session ends.";
                break;

            case PermissionRequestMcp mcp
                when !string.IsNullOrWhiteSpace(mcp.ServerName)
                     && !string.IsNullOrWhiteSpace(mcp.ToolName):
                approval = new PermissionDecisionApproveForSessionApprovalMcp
                {
                    ServerName = mcp.ServerName,
                    ToolName = mcp.ToolName
                };
                scopeDescription = $"MCP tool {mcp.ServerName}/{mcp.ToolName} until this Copilot session ends.";
                break;

            case PermissionRequestUrl url when TryGetPermissionDomain(url.Url, out var resolvedDomain):
                domain = resolvedDomain;
                scopeDescription = $"URL domain {resolvedDomain} until this Copilot session ends.";
                break;

            case PermissionRequestCustomTool tool when !string.IsNullOrWhiteSpace(tool.ToolName):
                approval = new PermissionDecisionApproveForSessionApprovalCustomTool
                {
                    ToolName = tool.ToolName
                };
                scopeDescription = $"custom tool {tool.ToolName} until this Copilot session ends.";
                break;

            default:
                decision = null;
                scopeDescription = null;
                return false;
        }

        decision = new PermissionDecisionApproveForSession
        {
            Approval = approval,
            Domain = domain
        };
        return true;
    }

    internal static bool IsAllowlisted(PermissionRequest request, IReadOnlyList<string>? allowlist)
    {
        var allowed = allowlist ?? [];
        return request switch
        {
            PermissionRequestRead read => allowed.Any(value => PathOrNameMatches(read.Path, value)),
            PermissionRequestMcp mcp => mcp.ReadOnly == true && allowed.Any(value => NameMatches($"{mcp.ServerName}/{mcp.ToolName}", value) || NameMatches(mcp.ToolName, value)),
            PermissionRequestShell shell => shell.HasWriteFileRedirection != true
                && shell.RequestSandboxBypass != true
                && shell.Commands?.Any() == true
                && shell.Commands.All(command => command.ReadOnly == true && allowed.Any(value => NameMatches(command.Identifier, value))),
            PermissionRequestCustomTool tool => !CopilotProjectFileTool.IsWrite(tool.ToolName) && allowed.Any(value => NameMatches(tool.ToolName, value)),
            _ => false
        };
    }

    internal static string DescribePermission(PermissionRequest request)
    {
        var details = request switch
        {
            PermissionRequestRead read => $"Read path: {read.Path}\nIntention: {read.Intention ?? "unspecified"}",
            PermissionRequestWrite write => $"Write file: {write.FileName}\nIntention: {write.Intention ?? "unspecified"}",
            PermissionRequestShell shell => $"Shell command: {shell.FullCommandText ?? "unspecified"}\nIntention: {shell.Intention ?? "unspecified"}",
            PermissionRequestMcp mcp => $"MCP tool: {mcp.ServerName}/{mcp.ToolName}\nRead-only: {mcp.ReadOnly}",
            PermissionRequestUrl url => $"URL access: {url.Url}\nIntention: {url.Intention ?? "unspecified"}",
            PermissionRequestCustomTool tool when CopilotProjectFileTool.IsProjectTool(tool.ToolName) =>
                $"{(CopilotProjectFileTool.IsWrite(tool.ToolName) ? "Write file" : "Read path")}: {CopilotProjectFileTool.RequiredString(CopilotProjectFileTool.Arguments(tool.Args), "path")}\nProject operation: {tool.ToolName}",
            PermissionRequestCustomTool tool => $"Custom tool: {tool.ToolName}\nDescription: {tool.ToolDescription ?? "unspecified"}",
            _ => $"Permission kind: {request.Kind}"
        };

        var warning = request switch
        {
            PermissionRequestShell shell => shell.Warning,
            _ => null
        };
        var sandboxBypass = request switch
        {
            PermissionRequestRead read => (read.RequestSandboxBypass, read.RequestSandboxBypassReason),
            PermissionRequestWrite write => (write.RequestSandboxBypass, write.RequestSandboxBypassReason),
            PermissionRequestShell shell => (shell.RequestSandboxBypass, shell.RequestSandboxBypassReason),
            PermissionRequestUrl url => (url.RequestSandboxBypass, url.RequestSandboxBypassReason),
            _ => ((bool?)false, (string?)null)
        };
        var reportsSandboxBypass = request is PermissionRequestRead
            or PermissionRequestWrite
            or PermissionRequestShell
            or PermissionRequestUrl;

        if (!string.IsNullOrWhiteSpace(warning))
            details += $"\nWarning: {warning}";
        if (sandboxBypass.Item1 == true)
            details += $"\nSandbox bypass requested: yes ({sandboxBypass.Item2 ?? "no reason supplied"})";
        else if (reportsSandboxBypass)
            details += "\nSandbox bypass requested: no";
        return details;
    }

    private static bool TryGetPermissionDomain(string? value, out string domain)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && !string.IsNullOrWhiteSpace(uri.Host))
        {
            domain = uri.IdnHost;
            return true;
        }

        domain = string.Empty;
        return false;
    }

    private static bool NameMatches(string? name, string candidate)
        => !string.IsNullOrWhiteSpace(name) && (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase) || candidate == "*");

    private static bool PathOrNameMatches(string? path, string candidate)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (candidate == "*")
            return true;
        var fullPath = Path.GetFullPath(path);
        var fullCandidate = Path.GetFullPath(candidate);
        return string.Equals(fullPath, fullCandidate, StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(fullCandidate.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeNullable(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed class GitHubCopilotSdkSession : ICopilotSdkSession
{
    private readonly CopilotSession _session;
    private readonly CopilotRuntimeConfiguration _configuration;

    private readonly ICopilotFileAccessPolicy? _filePolicy;
    private readonly CopilotTransientSessionState? _state;

    public GitHubCopilotSdkSession(CopilotSession session, CopilotRuntimeConfiguration configuration, ICopilotFileAccessPolicy? filePolicy = null, CopilotTransientSessionState? state = null)
    {
        _session = session;
        _configuration = configuration;
        _filePolicy = filePolicy;
        _state = state;
    }

    public string SessionId => _session.SessionId;

    public async Task<CopilotSendResult> SendAsync(string handle, CopilotSendRequest request, CancellationToken cancellationToken)
    {
        var observations = new CopilotExecutionObservations(SessionId, _state);
        if (_configuration.ExecutionBounds?.AdaptiveActions is { } adaptive)
            adaptive.ExecutionObservations = observations.Snapshot;
        var events = new List<CopilotStreamEvent>
        {
            new("request_send", "thinking", "Sending a message to Copilot.", DateTimeOffset.UtcNow)
        };
        void Report(CopilotStreamEvent value)
        {
            lock (events) events.Add(value);
            try { request.Progress?.Invoke(value); } catch { /* Progress cannot alter execution. */ }
        }
        using var subscription = _session.On<SessionEvent>(evt =>
        {
            observations.Observe(evt);
            if (MapProgressEvent(evt) is { } progress) Report(progress);
        });

        var finalized = false;
        async Task VerifyBoundaryAsync()
        {
            if (finalized) return;
            finalized = true;
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            shutdown.CancelAfter(TimeSpan.FromSeconds(2));
            await observations.WaitForIdleAsync(shutdown.Token);
            if (!observations.VerifiedTerminalCompletion && !shutdown.IsCancellationRequested)
            {
                try { observations.MergeHistory(await _session.GetEventsAsync(shutdown.Token).WaitAsync(shutdown.Token)); }
                catch (Exception historyError) when (historyError is not OutOfMemoryException) { /* Missing delivery remains unknown. */ }
            }
        }
        try
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds ?? _configuration.RequestTimeoutSeconds));
            var rejection = _configuration.ExecutionBounds?.ProviderRejected ?? _configuration.LogicalInferenceBudget?.ProviderRejected ?? default;
            using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, rejection);
            var response = await _session.SendAndWaitAsync(new MessageOptions
            {
                Prompt = request.Prompt,
                Mode = request.DeliveryMode,
                AgentMode = ParseAgentMode(request.AgentMode),
                RequestHeaders = request.RequestHeaders?.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
                Attachments = BuildAttachments(request.Attachments, _configuration.WorkingDirectory, _filePolicy)
            }, timeout, send.Token);
            rejection.ThrowIfCancellationRequested();

            var content = response?.Data?.Content;
            if (_configuration.LogicalInferenceBudget is { } completedBudget)
            {
                completedBudget.CloseAdmissions();
                await VerifyBoundaryAsync();
            }
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidOperationException("GitHub Copilot returned an empty response.");
            if (_configuration.LogicalInferenceBudget is not null && !observations.VerifiedTerminalCompletion)
                throw new InvalidOperationException("GitHub Copilot did not establish completion of its external operations.");
            Report(new CopilotStreamEvent("completed", "info", "Copilot completed the message.", DateTimeOffset.UtcNow));
            return new CopilotSendResult(handle, SessionId, content, response?.Data?.Model, events.ToArray()) { ToolExecutions = observations.Snapshot(), OutputLogs = _state?.OutputSnapshot() ?? new Dictionary<string, string>(), Usage = new CopilotUsage(response?.Data?.OutputTokens, response?.Data?.RequestId, response?.Data?.InteractionId) };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && (_configuration.ExecutionBounds is not null || _configuration.LogicalInferenceBudget is not null))
        {
            if (_configuration.ExecutionBounds is null && _configuration.LogicalInferenceBudget is { } logical)
            {
                if (!observations.ContextLimit || logical.AdmissionStop is not null || cancellationToken.IsCancellationRequested) logical.CloseAdmissions();
                await VerifyBoundaryAsync();
            }
            CopilotStreamEvent[] captured; lock (events) captured = events.ToArray();
            throw observations.Interrupted(handle, SessionId, ex, _configuration.ExecutionBounds, cancellationToken, _configuration.LogicalInferenceBudget, captured);
        }
    }

    public async Task<IReadOnlyList<CopilotHistoryEvent>> GetHistoryAsync(CancellationToken cancellationToken)
    {
        var events = await _session.GetEventsAsync(cancellationToken);
        return events.Select(static evt => evt switch
        {
            AssistantMessageEvent assistant => new CopilotHistoryEvent(evt.Type, assistant.Data.Content),
            UserMessageEvent user => new CopilotHistoryEvent(evt.Type, user.Data.Content),
            AssistantReasoningEvent or AssistantReasoningDeltaEvent => new CopilotHistoryEvent(evt.Type, null),
            _ => new CopilotHistoryEvent(evt.Type, null)
        }).ToArray();
    }

    public Task AbortAsync(CancellationToken cancellationToken) => _session.AbortAsync(cancellationToken);

    public Task SetModelAsync(string model, string? reasoningEffort, CancellationToken cancellationToken)
        => string.IsNullOrWhiteSpace(reasoningEffort)
            ? _session.SetModelAsync(model, cancellationToken)
            : _session.SetModelAsync(model, reasoningEffort, null, cancellationToken);

    public async Task<string> GetModeAsync(CancellationToken cancellationToken)
        => (await _session.Rpc.Mode.GetAsync(cancellationToken)).Value;

    public Task SetModeAsync(string mode, CancellationToken cancellationToken)
        => _session.Rpc.Mode.SetAsync(new SessionMode(mode), cancellationToken: cancellationToken);

    public async Task<CopilotPlanResult> ReadPlanAsync(CancellationToken cancellationToken)
    {
        var result = await _session.Rpc.Plan.ReadAsync(cancellationToken);
        return new CopilotPlanResult(result.Exists, result.Content);
    }

    public Task UpdatePlanAsync(string content, CancellationToken cancellationToken) => _session.Rpc.Plan.UpdateAsync(content, cancellationToken);

    public Task DeletePlanAsync(CancellationToken cancellationToken) => _session.Rpc.Plan.DeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ListWorkspaceFilesAsync(CancellationToken cancellationToken)
        => (await _session.Rpc.Workspaces.ListFilesAsync(cancellationToken)).Files.ToArray();

    public async Task<CopilotWorkspaceFileResult> ReadWorkspaceFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _session.Rpc.Workspaces.ReadFileAsync(path, cancellationToken);
            return new CopilotWorkspaceFileResult(path, result.Content, true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or KeyNotFoundException)
        {
            return new CopilotWorkspaceFileResult(path, null, false);
        }
    }

    public Task CreateWorkspaceFileAsync(string path, string content, CancellationToken cancellationToken)
        => _session.Rpc.Workspaces.CreateFileAsync(path, content, cancellationToken);

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private static IList<Attachment>? BuildAttachments(IReadOnlyList<CopilotAttachment>? attachments, string workingDirectory, ICopilotFileAccessPolicy? policy)
    {
        if (attachments is null || attachments.Count == 0)
            return null;

        var root = Path.GetFullPath(workingDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return attachments.Select<CopilotAttachment, Attachment>(attachment => attachment.Type.Trim().ToLowerInvariant() switch
        {
            "file" => BuildFileAttachment(attachment, root, policy),
            "blob" => new AttachmentBlob
            {
                Data = attachment.Content ?? throw new ArgumentException("Blob attachments require base64 content."),
                MimeType = attachment.MimeType ?? "application/octet-stream",
                DisplayName = attachment.Path
            },
            _ => throw new ArgumentException($"Unsupported GA attachment type '{attachment.Type}'. Supported types: file, blob.")
        }).ToArray();
    }

    private static AgentMode? ParseAgentMode(string? mode)
        => mode?.Trim().ToLowerInvariant() switch
        {
            null or "" => null,
            "interactive" => AgentMode.Interactive,
            "plan" => AgentMode.Plan,
            "autopilot" => AgentMode.Autopilot,
            _ => throw new ArgumentException("agentMode must be interactive, plan, or autopilot.")
        };

    private static AttachmentFile BuildFileAttachment(CopilotAttachment attachment, string root, ICopilotFileAccessPolicy? policy)
    {
        if (string.IsNullOrWhiteSpace(attachment.Path))
            throw new ArgumentException("File attachments require a path.");
        var fullPath = Path.GetFullPath(Path.IsPathFullyQualified(attachment.Path) ? attachment.Path : Path.Combine(root, attachment.Path));
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            throw new UnauthorizedAccessException("File attachments must be existing files inside the configured working directory.");
        policy?.ValidateRead(fullPath);
        return new AttachmentFile { Path = fullPath, DisplayName = Path.GetFileName(fullPath) };
    }

    internal static CopilotStreamEvent? MapProgressEvent(SessionEvent evt)
        => evt is AssistantReasoningEvent or AssistantReasoningDeltaEvent ? null
            : new CopilotStreamEvent(evt.Type, "thinking", SafeEventMessage(evt), evt.Timestamp);

    private static string SafeEventMessage(SessionEvent evt)
        => evt switch
        {
            AssistantMessageStartEvent => "Copilot started an assistant message.",
            AssistantMessageDeltaEvent => "Copilot streamed assistant output.",
            AssistantMessageEvent => "Copilot produced an assistant message.",
            ToolExecutionStartEvent => "Copilot started a tool.",
            ToolExecutionCompleteEvent => "Copilot completed a tool.",
            PermissionRequestedEvent => "Copilot requested permission.",
            UserInputRequestedEvent => "Copilot requested user input.",
            AbortEvent => "The Copilot turn was aborted.",
            _ => $"Copilot event: {evt.Type}."
        };
}
