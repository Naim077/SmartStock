using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Services.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AIMS.Services.Services;

public sealed class AiAssistantService : IAiAssistantService
{
    private const string DefaultGeminiModel = "gemini-3.5-flash-lite";
    private const string DefaultOpenAiModel = "gpt-4o-mini";
    private const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";
    private const int MaxQuestionLength = 2000;
    private const int MaxHistoryTurns = 6;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly AiAssistantOptions _options;
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly IAiChatLogFacade _chatLogFacade;
    private readonly IAiToolCallLogFacade _toolCallLogFacade;
    private readonly IAiInventoryDataToolService _toolService;
    private readonly AiApiKeyProtector _apiKeyProtector;
    private readonly ILogger<AiAssistantService> _logger;

    public AiAssistantService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IOptions<AiAssistantOptions> options,
        IBusinessSettingsFacade settingsFacade,
        IWarehouseFacade warehouseFacade,
        IAiChatLogFacade chatLogFacade,
        IAiToolCallLogFacade toolCallLogFacade,
        IAiInventoryDataToolService toolService,
        AiApiKeyProtector apiKeyProtector,
        ILogger<AiAssistantService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _options = options.Value;
        _settingsFacade = settingsFacade;
        _warehouseFacade = warehouseFacade;
        _chatLogFacade = chatLogFacade;
        _toolCallLogFacade = toolCallLogFacade;
        _toolService = toolService;
        _apiKeyProtector = apiKeyProtector;
        _logger = logger;
    }

    public async Task<AiAssistantStatus> GetStatusAsync(
        Guid userId,
        bool isOwner,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        var config = ResolveEffectiveConfig(settings);
        var hasSettingsRow = settings != null;
        var enabledInSettings = settings?.LlmEnabled ?? true;

        var warehouses = await ResolveAccessibleWarehousesAsync(userId, isOwner);
        var budgetMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var monthlyTokensUsed = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.BudgetMonth.Year == budgetMonth.Year && x.BudgetMonth.Month == budgetMonth.Month)
            .Sum(x => (long)x.InputTokens + x.OutputTokens);

        var hasApiKey = !string.IsNullOrWhiteSpace(config.ApiKey);
        var hasBaseUrl = config.Provider != "openai-compatible" || !string.IsNullOrWhiteSpace(config.BaseUrl);
        var isReady = enabledInSettings && hasApiKey && hasBaseUrl && warehouses.Count > 0;

        string? statusMessage = null;
        if (!enabledInSettings)
        {
            statusMessage = "LLM integration is disabled in Business Settings. An Owner can enable it under Settings → AI and notifications.";
        }
        else if (config.ApiKeySource == "decrypt_error")
        {
            statusMessage = "The saved API key could not be decrypted on this server. Please re-enter it in Settings → AI and notifications.";
        }
        else if (!hasApiKey)
        {
            statusMessage = "API key not configured yet. An Owner can enter and save it in Settings → AI and notifications.";
        }
        else if (!hasBaseUrl)
        {
            statusMessage = "Custom BaseUrl is required for the openai-compatible provider. Configure AiAssistant:BaseUrl in appsettings or environment variables.";
        }
        else if (warehouses.Count == 0)
        {
            statusMessage = "No active warehouses are assigned to your account. Ask an Owner to assign a warehouse.";
        }

        var rpmLimit = settings?.LlmRequestsPerMinute > 0
            ? settings.LlmRequestsPerMinute
            : Math.Max(0, _options.DefaultRequestsPerMinute);

        return new AiAssistantStatus(
            IsReady: isReady,
            EnabledInSettings: enabledInSettings,
            HasSettingsRow: hasSettingsRow,
            HasApiKey: hasApiKey,
            ApiKeySource: config.ApiKeySource,
            MaskedApiKeyHint: AiApiKeyProtector.MaskHint(config.ApiKey),
            Provider: config.Provider,
            Model: config.Model,
            BaseUrl: config.BaseUrl,
            RequestsPerMinuteLimit: rpmLimit,
            MonthlyTokenBudget: settings?.LlmMonthlyTokenBudget ?? 0,
            MonthlyTokensUsed: monthlyTokensUsed,
            AccessibleWarehouses: warehouses.Select(w => w.Name).ToList(),
            StatusMessage: statusMessage);
    }

    public async Task<AiAssistantResponse> AskAsync(
        AiAssistantRequest request,
        CancellationToken cancellationToken = default)
    {
        var startedUtc = DateTime.UtcNow;
        var sessionId = request.SessionId.HasValue && request.SessionId.Value != Guid.Empty
            ? request.SessionId.Value
            : Guid.NewGuid();
        var stopwatch = Stopwatch.StartNew();

        var rawQuestion = request.Question?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawQuestion))
        {
            return new AiAssistantResponse(
                null, sessionId, "InvalidRequest", null, null, null, 0, 0, 0,
                "EMPTY_QUESTION", "Please enter a question for the AI Assistant.", startedUtc, []);
        }

        if (rawQuestion.Length > MaxQuestionLength)
            rawQuestion = rawQuestion[..MaxQuestionLength];

        var redactedQuestion = AiTextRedactor.Redact(rawQuestion, MaxQuestionLength);
        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        var config = ResolveEffectiveConfig(settings);
        var budgetMonth = new DateTime(startedUtc.Year, startedUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var retentionMonths = Math.Max(1, (int)(settings?.ChatRetentionMonths ?? 12));

        var chatLog = new AiChatLog
        {
            UserId = request.UserId,
            CorrelationId = sessionId,
            StartedUtc = startedUtc,
            Status = "Running",
            Provider = config.Provider,
            Model = config.Model,
            QuestionRedacted = redactedQuestion,
            BudgetMonth = budgetMonth,
            ReservedTokens = Math.Max(256, _options.MaxOutputTokens),
            InputTokens = 0,
            OutputTokens = 0,
            RetainUntilUtc = startedUtc.AddMonths(retentionMonths),
            LegalHold = settings?.LegalHold ?? false
        };

        var enabledInSettings = settings?.LlmEnabled ?? true;
        if (!enabledInSettings)
        {
            chatLog.Status = "NotConfigured";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = "LLM_DISABLED";
            return BuildFailure(chatLog, "LLM integration is currently disabled in Business Settings.", []);
        }

        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            chatLog.Status = "NotConfigured";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = config.ApiKeySource == "decrypt_error" ? "API_KEY_DECRYPT_FAILED" : "API_KEY_MISSING";
            var msg = config.ApiKeySource == "decrypt_error"
                ? "The saved API key could not be decrypted. Please ask an Owner to re-enter it in Settings."
                : "No AI API key is configured. An Owner can add it in Settings → AI and notifications.";
            return BuildFailure(chatLog, msg, []);
        }

        if (config.Provider == "openai-compatible" && string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            chatLog.Status = "NotConfigured";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = "BASE_URL_MISSING";
            return BuildFailure(chatLog, "AiAssistant:BaseUrl must be configured for the openai-compatible provider.", []);
        }

        var accessibleWarehouses = await ResolveAccessibleWarehousesAsync(request.UserId, request.IsOwner);
        var accessibleWarehouseIds = accessibleWarehouses.Select(w => w.WarehouseId).ToHashSet();
        if (accessibleWarehouseIds.Count == 0)
        {
            chatLog.Status = "Failed";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = "NO_WAREHOUSE_SCOPE";
            await TryAddChatLogAsync(chatLog);
            return BuildFailure(chatLog, "You do not have access to any active warehouses.", []);
        }

        // Rate limit & monthly budget checks against persisted chat logs.
        var allLogs = await _chatLogFacade.GetAiChatLogsAsync();
        var rpmLimit = settings?.LlmRequestsPerMinute > 0
            ? settings.LlmRequestsPerMinute
            : Math.Max(0, _options.DefaultRequestsPerMinute);

        if (rpmLimit > 0)
        {
            var windowStart = startedUtc.AddMinutes(-1);
            var recentCount = allLogs.Count(x => x.UserId == request.UserId && x.StartedUtc >= windowStart);
            if (recentCount >= rpmLimit)
            {
                chatLog.Status = "RateLimited";
                chatLog.CompletedUtc = DateTime.UtcNow;
                chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
                chatLog.SafeFailureCode = "RATE_LIMITED";
                await TryAddChatLogAsync(chatLog);
                return BuildFailure(chatLog, $"Rate limit reached ({rpmLimit} requests per minute). Please wait a moment and try again.", []);
            }
        }

        var monthlyBudget = settings?.LlmMonthlyTokenBudget ?? 0;
        if (monthlyBudget > 0)
        {
            var usedThisMonth = allLogs
                .Where(x => x.BudgetMonth.Year == budgetMonth.Year && x.BudgetMonth.Month == budgetMonth.Month)
                .Sum(x => (long)x.InputTokens + x.OutputTokens);

            if (usedThisMonth >= monthlyBudget)
            {
                chatLog.Status = "BudgetExceeded";
                chatLog.CompletedUtc = DateTime.UtcNow;
                chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
                chatLog.SafeFailureCode = "MONTHLY_BUDGET_EXCEEDED";
                await TryAddChatLogAsync(chatLog);
                return BuildFailure(chatLog, $"Monthly token budget ({monthlyBudget:N0} tokens) has been reached. An Owner can adjust it in Settings.", []);
            }
        }

        // Persist the initial chat log row so tool-call rows can reference AiChatLogId.
        var persistedLog = await TryAddChatLogAsync(chatLog);
        var toolSummaries = new List<AiToolCallSummary>();
        var stepCounter = (short)0;

        var businessName = string.IsNullOrWhiteSpace(settings?.BusinessName) ? "SmartStock" : settings.BusinessName.Trim();
        var currencyCode = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode.Trim().ToUpperInvariant();
        var timeZoneId = string.IsNullOrWhiteSpace(settings?.TimeZoneId) ? BangladeshTime.TimeZoneId : settings.TimeZoneId.Trim();
        var expiryDays = settings?.ExpiryWarningDays > 0 ? settings.ExpiryWarningDays : 30;
        var systemPrompt = BuildSystemPrompt(
            businessName,
            currencyCode,
            timeZoneId,
            request.IsOwner ? "Owner" : "Manager",
            accessibleWarehouses.Select(w => w.Name).ToList());

        // Prefer client-supplied history; if resuming a persisted session with no client history, reconstruct from saved turns.
        var sanitizedHistory = SanitizeHistory(request.History);
        if (sanitizedHistory.Count == 0 && request.SessionId.HasValue && request.SessionId.Value != Guid.Empty)
        {
            var priorTurns = allLogs
                .Where(x => x.UserId == request.UserId &&
                            x.CorrelationId == sessionId &&
                            x.Status == "Completed" &&
                            !string.IsNullOrWhiteSpace(x.AnswerRedacted))
                .OrderBy(x => x.StartedUtc)
                .ThenBy(x => x.AiChatLogId)
                .TakeLast(MaxHistoryTurns / 2)
                .SelectMany(x => new[]
                {
                    new AiConversationTurn("user", x.QuestionRedacted),
                    new AiConversationTurn("assistant", x.AnswerRedacted!)
                })
                .ToList();

            sanitizedHistory = SanitizeHistory(priorTurns);
        }
        var toolDefs = _toolService.GetToolDefinitions();

        async Task<AiToolExecutionResult> ExecuteAndLogToolAsync(string toolName, JsonElement args)
        {
            var result = await _toolService.ExecuteToolAsync(
                toolName,
                args,
                accessibleWarehouseIds,
                currencyCode,
                timeZoneId,
                expiryDays,
                isOwner: request.IsOwner,
                actorUserId: request.UserId,
                cancellationToken: cancellationToken);

            stepCounter++;
            var summary = new AiToolCallSummary(
                stepCounter,
                result.ToolName,
                result.SafeOutcomeCode,
                result.DataAsOfUtc,
                result.WasTruncated,
                result.ResultDescriptorJson);
            toolSummaries.Add(summary);

            if (persistedLog && chatLog.AiChatLogId > 0)
            {
                try
                {
                    await _toolCallLogFacade.AddAiToolCallLogAsync(new AiToolCallLog
                    {
                        AiChatLogId = chatLog.AiChatLogId,
                        StepNo = stepCounter,
                        ToolName = result.ToolName,
                        ParametersRedactedJson = AiTextRedactor.Redact(args.GetRawText(), 2000),
                        ResultDescriptorRedactedJson = AiTextRedactor.Redact(result.ResultDescriptorJson, 2000),
                        ForecastRunId = result.ForecastRunId,
                        SuggestionId = result.SuggestionId,
                        CalledUtc = DateTime.UtcNow,
                        DataAsOfUtc = result.DataAsOfUtc,
                        WasTruncated = result.WasTruncated,
                        SafeOutcomeCode = result.SafeOutcomeCode
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to persist AiToolCallLog row for chat {ChatLogId}", chatLog.AiChatLogId);
                }
            }

            return result;
        }

        try
        {
            var providerResult = config.Provider == "gemini"
                ? await RunGeminiAsync(config, systemPrompt, sanitizedHistory, rawQuestion, toolDefs, ExecuteAndLogToolAsync, cancellationToken)
                : await RunOpenAiCompatibleAsync(config, systemPrompt, sanitizedHistory, rawQuestion, toolDefs, ExecuteAndLogToolAsync, cancellationToken);

            stopwatch.Stop();
            chatLog.Status = "Completed";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.InputTokens = providerResult.InputTokens;
            chatLog.OutputTokens = providerResult.OutputTokens;
            chatLog.AnswerRedacted = AiTextRedactor.Redact(providerResult.Answer, 12000);
            chatLog.SafeFailureCode = null;

            if (persistedLog)
                await TryUpdateChatLogAsync(chatLog);

            return new AiAssistantResponse(
                chatLog.AiChatLogId > 0 ? chatLog.AiChatLogId : null,
                sessionId,
                chatLog.Status,
                providerResult.Answer,
                chatLog.Provider,
                chatLog.Model,
                chatLog.InputTokens,
                chatLog.OutputTokens,
                chatLog.LatencyMilliseconds,
                null,
                null,
                chatLog.StartedUtc,
                toolSummaries);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            chatLog.Status = "Failed";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = "PROVIDER_TIMEOUT";
            if (persistedLog) await TryUpdateChatLogAsync(chatLog);
            return BuildFailure(chatLog, "The AI provider timed out. Please try again with a shorter question.", toolSummaries);
        }
        catch (AiProviderException ex)
        {
            stopwatch.Stop();
            _logger.LogWarning("AI provider error ({Code}, HTTP {Status}) for session {SessionId}", ex.SafeCode, ex.StatusCode, sessionId);
            chatLog.Status = "Failed";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = ex.SafeCode;
            if (persistedLog) await TryUpdateChatLogAsync(chatLog);
            return BuildFailure(chatLog, ex.UserMessage, toolSummaries);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Unexpected AI assistant failure for session {SessionId}", sessionId);
            chatLog.Status = "Failed";
            chatLog.CompletedUtc = DateTime.UtcNow;
            chatLog.LatencyMilliseconds = (int)stopwatch.ElapsedMilliseconds;
            chatLog.SafeFailureCode = "UNEXPECTED_ERROR";
            if (persistedLog) await TryUpdateChatLogAsync(chatLog);
            return BuildFailure(chatLog, "The AI Assistant encountered an unexpected error. Please try again.", toolSummaries);
        }
    }

    private async Task<ProviderCompletionResult> RunGeminiAsync(
        EffectiveProviderConfig config,
        string systemPrompt,
        IReadOnlyList<AiConversationTurn> history,
        string question,
        IReadOnlyList<AiToolDefinition> toolDefs,
        Func<string, JsonElement, Task<AiToolExecutionResult>> executeTool,
        CancellationToken cancellationToken)
    {
        var baseUrl = string.IsNullOrWhiteSpace(config.BaseUrl)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : config.BaseUrl.TrimEnd('/');
        var endpoint = $"{baseUrl}/models/{Uri.EscapeDataString(config.Model)}:generateContent";

        var contents = new JsonArray();
        foreach (var turn in history)
        {
            var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
            contents.Add(new JsonObject
            {
                ["role"] = role,
                ["parts"] = new JsonArray { new JsonObject { ["text"] = turn.Content } }
            });
        }

        contents.Add(new JsonObject
        {
            ["role"] = "user",
            ["parts"] = new JsonArray { new JsonObject { ["text"] = question } }
        });

        var functionDeclarations = new JsonArray();
        foreach (var def in toolDefs)
        {
            functionDeclarations.Add(new JsonObject
            {
                ["name"] = def.Name,
                ["description"] = def.Description,
                ["parameters"] = JsonNode.Parse(def.ParametersSchema.GetRawText())
            });
        }

        var client = CreateHttpClient();
        var totalInputTokens = 0;
        var totalOutputTokens = 0;
        var maxRounds = Math.Clamp(_options.MaxToolRounds, 1, 6);

        for (var round = 0; round <= maxRounds; round++)
        {
            var body = new JsonObject
            {
                ["systemInstruction"] = new JsonObject
                {
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = systemPrompt } }
                },
                ["contents"] = contents.DeepClone(),
                ["tools"] = new JsonArray
                {
                    new JsonObject { ["functionDeclarations"] = functionDeclarations.DeepClone() }
                },
                ["generationConfig"] = new JsonObject
                {
                    ["temperature"] = _options.Temperature,
                    ["maxOutputTokens"] = Math.Clamp(_options.MaxOutputTokens, 200, 4096)
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Add("x-goog-api-key", config.ApiKey);
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await client.SendAsync(req, cancellationToken);
            var jsonText = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API returned HTTP {StatusCode} for model {Model}: {Body}",
                    (int)resp.StatusCode, config.Model,
                    jsonText.Length > 500 ? jsonText[..500] : jsonText);
                throw MapHttpError((int)resp.StatusCode, "gemini");
            }

            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            if (root.TryGetProperty("usageMetadata", out var usage))
            {
                if (usage.TryGetProperty("promptTokenCount", out var pTokens))
                    totalInputTokens += pTokens.GetInt32();
                if (usage.TryGetProperty("candidatesTokenCount", out var cTokens))
                    totalOutputTokens += cTokens.GetInt32();
            }

            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                throw new AiProviderException("EMPTY_RESPONSE", 502, "The AI provider returned no response. Please rephrase your question.");

            var candidate = candidates[0];
            if (!candidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.GetArrayLength() == 0)
            {
                throw new AiProviderException("EMPTY_CONTENT", 502, "The AI provider returned empty content.");
            }

            var functionCalls = new List<(string Name, JsonElement Args)>();
            var textBuilder = new StringBuilder();

            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("functionCall", out var fc) && fc.TryGetProperty("name", out var nameEl))
                {
                    var name = nameEl.GetString() ?? string.Empty;
                    var args = fc.TryGetProperty("args", out var argsEl)
                        ? argsEl.Clone()
                        : JsonDocument.Parse("{}").RootElement.Clone();
                    functionCalls.Add((name, args));
                }
                else if (part.TryGetProperty("text", out var textEl))
                {
                    var text = textEl.GetString();
                    if (!string.IsNullOrEmpty(text))
                        textBuilder.Append(text);
                }
            }

            if (functionCalls.Count == 0 || round == maxRounds)
            {
                var answer = textBuilder.ToString().Trim();
                if (string.IsNullOrWhiteSpace(answer))
                    answer = "I retrieved the data but could not generate a summary. Please try asking in a more specific way.";

                return new ProviderCompletionResult(answer, totalInputTokens, totalOutputTokens);
            }

            // Append model turn (preserving thought signatures if returned by Gemini 2.5+).
            contents.Add(JsonNode.Parse(content.GetRawText()));

            var responseParts = new JsonArray();
            foreach (var (toolName, args) in functionCalls)
            {
                var toolResult = await executeTool(toolName, args);
                responseParts.Add(new JsonObject
                {
                    ["functionResponse"] = new JsonObject
                    {
                        ["name"] = toolName,
                        ["response"] = JsonNode.Parse(toolResult.ResultJson)
                    }
                });
            }

            contents.Add(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = responseParts
            });
        }

        throw new AiProviderException("MAX_TOOL_ROUNDS", 502, "The AI Assistant exceeded the maximum number of data lookups for this request.");
    }

    private async Task<ProviderCompletionResult> RunOpenAiCompatibleAsync(
        EffectiveProviderConfig config,
        string systemPrompt,
        IReadOnlyList<AiConversationTurn> history,
        string question,
        IReadOnlyList<AiToolDefinition> toolDefs,
        Func<string, JsonElement, Task<AiToolExecutionResult>> executeTool,
        CancellationToken cancellationToken)
    {
        var baseUrl = string.IsNullOrWhiteSpace(config.BaseUrl)
            ? DefaultOpenAiBaseUrl
            : config.BaseUrl.TrimEnd('/');
        var endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/chat/completions";

        var messages = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = systemPrompt
            }
        };

        foreach (var turn in history)
        {
            var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
            messages.Add(new JsonObject
            {
                ["role"] = role,
                ["content"] = turn.Content
            });
        }

        messages.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = question
        });

        var tools = new JsonArray();
        foreach (var def in toolDefs)
        {
            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = def.Name,
                    ["description"] = def.Description,
                    ["parameters"] = JsonNode.Parse(def.ParametersSchema.GetRawText())
                }
            });
        }

        var client = CreateHttpClient();
        var totalInputTokens = 0;
        var totalOutputTokens = 0;
        var maxRounds = Math.Clamp(_options.MaxToolRounds, 1, 6);

        for (var round = 0; round <= maxRounds; round++)
        {
            var body = new JsonObject
            {
                ["model"] = config.Model,
                ["messages"] = messages.DeepClone(),
                ["tools"] = tools.DeepClone(),
                ["tool_choice"] = "auto",
                ["temperature"] = _options.Temperature,
                ["max_tokens"] = Math.Clamp(_options.MaxOutputTokens, 200, 4096)
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await client.SendAsync(req, cancellationToken);
            var jsonText = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("{Provider} API returned HTTP {StatusCode} for model {Model}: {Body}",
                    config.Provider, (int)resp.StatusCode, config.Model,
                    jsonText.Length > 500 ? jsonText[..500] : jsonText);
                throw MapHttpError((int)resp.StatusCode, config.Provider);
            }

            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var pTokens))
                    totalInputTokens += pTokens.GetInt32();
                if (usage.TryGetProperty("completion_tokens", out var cTokens))
                    totalOutputTokens += cTokens.GetInt32();
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                throw new AiProviderException("EMPTY_RESPONSE", 502, "The AI provider returned no choices.");

            var message = choices[0].GetProperty("message");
            var hasToolCalls = message.TryGetProperty("tool_calls", out var toolCallsEl) &&
                               toolCallsEl.ValueKind == JsonValueKind.Array &&
                               toolCallsEl.GetArrayLength() > 0;

            if (!hasToolCalls || round == maxRounds)
            {
                var contentText = message.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String
                    ? contentEl.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(contentText))
                    contentText = "I retrieved the data but could not generate a summary. Please try again.";

                return new ProviderCompletionResult(contentText, totalInputTokens, totalOutputTokens);
            }

            messages.Add(JsonNode.Parse(message.GetRawText()));

            foreach (var tc in toolCallsEl.EnumerateArray())
            {
                var callId = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                var fn = tc.GetProperty("function");
                var toolName = fn.GetProperty("name").GetString() ?? string.Empty;
                var rawArgs = fn.TryGetProperty("arguments", out var argsEl) ? argsEl.GetString() : "{}";

                JsonElement parsedArgs;
                try
                {
                    using var argDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawArgs) ? "{}" : rawArgs);
                    parsedArgs = argDoc.RootElement.Clone();
                }
                catch
                {
                    parsedArgs = JsonDocument.Parse("{}").RootElement.Clone();
                }

                var toolResult = await executeTool(toolName, parsedArgs);
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["content"] = toolResult.ResultJson
                });
            }
        }

        throw new AiProviderException("MAX_TOOL_ROUNDS", 502, "The AI Assistant exceeded the maximum number of data lookups for this request.");
    }

    private HttpClient CreateHttpClient()
    {
        var client = _httpClientFactory.CreateClient("AiAssistant");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 10, 120));
        return client;
    }

    private EffectiveProviderConfig ResolveEffectiveConfig(BusinessSettings? settings)
    {
        var rawProvider = !string.IsNullOrWhiteSpace(settings?.LlmProvider)
            ? settings.LlmProvider.Trim()
            : _options.Provider;

        var provider = rawProvider?.Trim().ToLowerInvariant() switch
        {
            "google" or "google-gemini" or "gemini" => "gemini",
            "openai" => "openai",
            "openai-compatible" or "compatible" or "groq" or "openrouter" or "deepseek" or "ollama" or "custom" => "openai-compatible",
            _ => "gemini"
        };

        var model = !string.IsNullOrWhiteSpace(settings?.LlmModel)
            ? settings.LlmModel.Trim()
            : !string.IsNullOrWhiteSpace(_options.Model)
                ? _options.Model.Trim()
                : provider == "openai" ? DefaultOpenAiModel : DefaultGeminiModel;

        var baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl) ? null : _options.BaseUrl.Trim();
        var (apiKey, apiKeySource) = ResolveApiKey(settings?.LlmSecretReference, provider);

        return new EffectiveProviderConfig(provider, model, apiKey, apiKeySource, baseUrl);
    }

    private (string? ApiKey, string Source) ResolveApiKey(string? secretReference, string provider)
    {
        // 1. Key saved by Owner in Settings (encrypted via ASP.NET Core Data Protection).
        if (AiApiKeyProtector.IsProtectedReference(secretReference))
        {
            if (_apiKeyProtector.TryUnprotect(secretReference, out var protectedKey))
                return (protectedKey, "database");

            _logger.LogWarning("Stored AI API key in BusinessSettings.LlmSecretReference could not be decrypted.");
            return (null, "decrypt_error");
        }

        // 2. Non-protected secret reference name pointing to a config key or environment variable.
        if (!string.IsNullOrWhiteSpace(secretReference))
        {
            var refKey = secretReference.Trim();
            var fromConfig = _configuration[refKey];
            if (!string.IsNullOrWhiteSpace(fromConfig))
                return (fromConfig.Trim(), "configuration");

            var fromEnv = Environment.GetEnvironmentVariable(refKey);
            if (!string.IsNullOrWhiteSpace(fromEnv))
                return (fromEnv.Trim(), "environment");
        }

        // 3. Standard AiAssistant:ApiKey (from User Secrets, appsettings, or AiAssistant__ApiKey).
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            return (_options.ApiKey.Trim(), "configuration");

        // 4. Provider-standard environment variables.
        string[] candidateEnvVars = provider switch
        {
            "gemini" => ["GEMINI_API_KEY", "GOOGLE_API_KEY", "AI_API_KEY"],
            "openai" => ["OPENAI_API_KEY", "AI_API_KEY"],
            _ => ["AI_API_KEY", "OPENAI_API_KEY", "GEMINI_API_KEY"]
        };

        foreach (var envVar in candidateEnvVars)
        {
            var value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(value))
                return (value.Trim(), "environment");
        }

        return (null, "none");
    }

    private async Task<List<Warehouse>> ResolveAccessibleWarehousesAsync(Guid userId, bool isOwner)
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        if (isOwner)
            return warehouses.OrderBy(w => w.Name).ToList();

        var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
        return warehouses
            .Where(w => assignedIds.Contains(w.WarehouseId))
            .OrderBy(w => w.Name)
            .ToList();
    }

    private static IReadOnlyList<AiConversationTurn> SanitizeHistory(IReadOnlyList<AiConversationTurn>? history)
    {
        if (history == null || history.Count == 0)
            return [];

        return history
            .Where(t => !string.IsNullOrWhiteSpace(t.Content) &&
                        (t.Role.Equals("user", StringComparison.OrdinalIgnoreCase) ||
                         t.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)))
            .TakeLast(MaxHistoryTurns)
            .Select(t => new AiConversationTurn(
                t.Role.ToLowerInvariant(),
                t.Content.Length > 2000 ? t.Content[..2000] : t.Content))
            .ToList();
    }

    private async Task<bool> TryAddChatLogAsync(AiChatLog log)
    {
        try
        {
            await _chatLogFacade.AddAiChatLogAsync(log);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to insert AiChatLog row for correlation {CorrelationId}", log.CorrelationId);
            return false;
        }
    }

    private async Task TryUpdateChatLogAsync(AiChatLog log)
    {
        try
        {
            await _chatLogFacade.UpdateAiChatLogAsync(log);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update AiChatLog row {ChatLogId}", log.AiChatLogId);
        }
    }

    private static AiAssistantResponse BuildFailure(
        AiChatLog chatLog,
        string userMessage,
        IReadOnlyList<AiToolCallSummary> toolSummaries) =>
        new(
            chatLog.AiChatLogId > 0 ? chatLog.AiChatLogId : null,
            chatLog.CorrelationId,
            chatLog.Status,
            null,
            chatLog.Provider,
            chatLog.Model,
            chatLog.InputTokens,
            chatLog.OutputTokens,
            chatLog.LatencyMilliseconds,
            chatLog.SafeFailureCode,
            userMessage,
            chatLog.StartedUtc,
            toolSummaries);

    private static AiProviderException MapHttpError(int statusCode, string provider) => statusCode switch
    {
        401 or 403 => new AiProviderException("PROVIDER_AUTH_FAILED", statusCode,
            $"Authentication with the {provider} API failed. Verify your API key configuration."),
        404 => new AiProviderException("PROVIDER_MODEL_NOT_FOUND", statusCode,
            $"The configured model or endpoint was not found by the {provider} API. Check the model name in Settings."),
        429 => new AiProviderException("PROVIDER_RATE_LIMITED", statusCode,
            $"The {provider} API rate limit or quota was reached. Please wait a moment and try again."),
        >= 500 => new AiProviderException("PROVIDER_UNAVAILABLE", statusCode,
            $"The {provider} API is temporarily unavailable (HTTP {statusCode}). Please try again shortly."),
        _ => new AiProviderException($"PROVIDER_HTTP_{statusCode}", statusCode,
            $"The {provider} API rejected the request (HTTP {statusCode}). Check your model and request settings.")
    };

    private static string BuildSystemPrompt(
        string businessName,
        string currencyCode,
        string timeZoneId,
        string role,
        IReadOnlyList<string> warehouseNames)
    {
        var whList = warehouseNames.Count > 0 ? string.Join(", ", warehouseNames) : "None";
        return $"""
        You are SmartStock AI, a concise, accurate inventory assistant for "{businessName}".
        User role: {role}.
        Accessible warehouses: {whList}.
        Business currency: {currencyCode}.
        Business time zone: {timeZoneId}.
        Current UTC time: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.

        Rules:
        1. ALWAYS call the provided tools to fetch real figures before answering questions about stock, products, batches, expiry, sales, purchase orders, reorder suggestions, categories, suppliers, customers, payments, or alerts.
        2. NEVER invent numbers, SKUs, dates, or warehouse names. If a tool returns no data or truncated results, explicitly say so.
        3. Stay strictly within the user's accessible warehouses returned by the tools.
        4. Format answers clearly using concise Markdown (short paragraphs, bullet lists, and Markdown tables when comparing multiple items). Always show currency as {currencyCode} where appropriate.
        5. Write access: {(role == "Owner" ? "As an Owner, you MAY use add_category, add_supplier, add_warehouse, add_product, update_product_image, and update_reorder_suggestion when explicitly asked by the user. For product creation, include image_url when the user supplies one. To change or remove an existing product image, first identify its product_id using search_products_stock, then call update_product_image; pass an empty image_url to remove the image. Only claim a URL was saved or changed when the tool confirms success. Always confirm the exact record ID and details created or updated. Do not claim to post ledger/payment documents or delete historical records." : "You are strictly read-only for non-Owner roles. Explain what an Owner should do in SmartStock if asked to make changes.")}
        6. Keep answers focused, practical, and easy for an Owner or Manager to scan quickly.
        """;
    }

    private sealed record EffectiveProviderConfig(string Provider, string Model, string? ApiKey, string ApiKeySource, string? BaseUrl);
    private sealed record ProviderCompletionResult(string Answer, int InputTokens, int OutputTokens);

    private sealed class AiProviderException : Exception
    {
        public string SafeCode { get; }
        public int StatusCode { get; }
        public string UserMessage { get; }

        public AiProviderException(string safeCode, int statusCode, string userMessage)
            : base(userMessage)
        {
            SafeCode = safeCode;
            StatusCode = statusCode;
            UserMessage = userMessage;
        }
    }
}
