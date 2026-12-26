using OpenAI.Chat;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Result of a chat completion request with tools.
/// </summary>
public record ChatCompletionResult
{
    /// <summary>Text response from the model (null if tool calls are returned).</summary>
    public string? Content { get; init; }

    /// <summary>Tool calls requested by the model (empty if content is returned).</summary>
    public IReadOnlyList<ChatToolCall> ToolCalls { get; init; } = [];

    /// <summary>The finish reason indicating why the model stopped.</summary>
    public ChatFinishReason FinishReason { get; init; }

    /// <summary>Whether the model wants to call tools.</summary>
    public bool HasToolCalls => ToolCalls.Count > 0;
}

/// <summary>
/// Interface for OpenAI client operations.
/// Enables unit testing of services that depend on AI completions.
/// </summary>
public interface IOpenAiClient
{
    /// <summary>
    /// Stream completion tokens as they are generated.
    /// </summary>
    /// <param name="prompt">The prompt to send to the model.</param>
    /// <param name="model">Optional model override. Defaults to configured SummarizeModel.</param>
    /// <param name="maxOutputTokens">Optional per-call MaxOutputTokens override. Defaults to configured value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    IAsyncEnumerable<string> StreamCompletionAsync(
        string prompt,
        string? model = null,
        int? maxOutputTokens = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get a complete response (non-streaming).
    /// </summary>
    /// <param name="prompt">The prompt to send to the model.</param>
    /// <param name="model">Optional model override. Defaults to configured SummarizeModel.</param>
    /// <param name="maxOutputTokens">Optional per-call MaxOutputTokens override. Defaults to configured value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<string> GetCompletionAsync(
        string prompt,
        string? model = null,
        int? maxOutputTokens = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stream completion for image/vision analysis using multimodal model.
    /// </summary>
    IAsyncEnumerable<string> StreamVisionCompletionAsync(
        string prompt,
        byte[] imageBytes,
        string mediaType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get a complete response for image/vision analysis (non-streaming).
    /// </summary>
    Task<string> GetVisionCompletionAsync(
        string prompt,
        byte[] imageBytes,
        string mediaType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Generate vector embeddings for text content.
    /// Uses configured embedding model and dimensions (default: text-embedding-3-large, 3072 dims).
    /// </summary>
    /// <param name="text">The text to generate embeddings for.</param>
    /// <param name="model">Optional model override. Defaults to configured EmbeddingModel.</param>
    /// <param name="dimensions">Optional dimensions override. Defaults to configured EmbeddingDimensions.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Vector embedding as float array.</returns>
    Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(
        string text,
        string? model = null,
        int? dimensions = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Generate vector embeddings for multiple texts in a batch.
    /// More efficient than individual calls for bulk operations.
    /// </summary>
    /// <param name="texts">The texts to generate embeddings for.</param>
    /// <param name="model">Optional model override. Defaults to configured EmbeddingModel.</param>
    /// <param name="dimensions">Optional dimensions override. Defaults to configured EmbeddingDimensions.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of vector embeddings in same order as input texts.</returns>
    Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
        IEnumerable<string> texts,
        string? model = null,
        int? dimensions = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Execute a chat completion with function calling tools.
    /// Used for agentic workflows where the model can call tools.
    /// </summary>
    /// <param name="messages">The conversation messages including system, user, assistant, and tool messages.</param>
    /// <param name="tools">The available tools the model can call.</param>
    /// <param name="model">Optional model override. Defaults to configured model.</param>
    /// <param name="maxOutputTokens">Optional per-call MaxOutputTokens override. Defaults to configured value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Chat completion result with either content or tool calls.</returns>
    Task<ChatCompletionResult> GetChatCompletionWithToolsAsync(
        IEnumerable<ChatMessage> messages,
        IEnumerable<ChatTool> tools,
        string? model = null,
        int? maxOutputTokens = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get a structured completion that conforms to a JSON schema.
    /// Uses constrained decoding (response_format: json_schema) to guarantee valid JSON output.
    /// Protected by circuit breaker - throws OpenAiCircuitBrokenException when open.
    /// </summary>
    /// <typeparam name="T">The type to deserialize the response into.</typeparam>
    /// <param name="messages">The conversation messages (system + user prompts).</param>
    /// <param name="jsonSchema">The JSON schema that the response must conform to.</param>
    /// <param name="schemaName">A name identifying the schema (e.g., "ClassificationResult").</param>
    /// <param name="deploymentName">The Azure OpenAI deployment name (e.g., gpt-4o-mini, gpt-4o).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The deserialized response of type T.</returns>
    Task<T> GetStructuredCompletionAsync<T>(
        IEnumerable<ChatMessage> messages,
        BinaryData jsonSchema,
        string schemaName,
        string deploymentName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get a structured completion as raw JSON string that conforms to a JSON schema.
    /// Uses constrained decoding (response_format: json_schema) to guarantee valid JSON output.
    /// Unlike the generic overload, this returns the raw JSON string without deserialization,
    /// suitable for dynamic schemas resolved at runtime (e.g., from JPS prompt definitions).
    /// Protected by circuit breaker - throws OpenAiCircuitBrokenException when open.
    /// </summary>
    /// <param name="prompt">The prompt text to send to the model.</param>
    /// <param name="jsonSchema">The JSON schema that the response must conform to.</param>
    /// <param name="schemaName">A name identifying the schema (e.g., "prompt_response").</param>
    /// <param name="model">Optional model override. Defaults to configured SummarizeModel.</param>
    /// <param name="maxOutputTokens">Optional per-call MaxOutputTokens override. Defaults to configured value.</param>
    /// <param name="temperature">
    /// Optional per-call temperature override (0.0–2.0). When null, defaults to <c>0.0f</c>
    /// for deterministic structured output — matching the sibling
    /// <c>GetStructuredCompletionAsync&lt;T&gt;</c> and <c>StreamStructuredCompletionAsync</c>
    /// hardcoded Temperature=0 behavior. Wave B-G9c1 (B6) fix; previously this method used
    /// the global <c>_options.Temperature</c> (default 0.3) which produced non-deterministic
    /// structured tool handler output. Callers needing creative variation (rare for structured
    /// schemas) pass an explicit non-zero value sourced from the per-action
    /// <c>sprk_analysisaction.sprk_temperature</c> column.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The raw JSON string response conforming to the schema.</returns>
    Task<string> GetStructuredCompletionRawAsync(
        string prompt,
        BinaryData jsonSchema,
        string schemaName,
        string? model = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="GetStructuredCompletionRawAsync"/> that also asks the model for the log probability of every token it wrote
    /// (spaarke-rules-engine-r1 task 509). The request is otherwise the same. A reasoning deployment does not support the option, so it is not
    /// asked and <see cref="StructuredCompletion.Tokens"/> is empty; a deployment that rejects the option fails the call.
    /// </summary>
    /// <remarks>Default-implemented so a test double that never scores needs no change; the real client overrides it.</remarks>
    Task<StructuredCompletion> GetStructuredCompletionWithProbabilitiesAsync(
        string prompt,
        BinaryData jsonSchema,
        string schemaName,
        string? model = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This client does not return token probabilities.");

    /// <summary>
    /// Stream a structured completion (json_schema strict mode + streaming). Yields raw content-token
    /// strings as Azure OpenAI emits them; the caller accumulates the tokens and
    /// parses them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Added to the interface in R5 task 012 (D2-03 summarize boundary) so that
    /// the orchestrator can be unit-tested against a mocked <see cref="IOpenAiClient"/> while still
    /// honoring ADR-010 (concrete-by-default consumer; interface kept only because OpenAiClient
    /// was already an interface for the same testability reason). Live implementation lives on
    /// <see cref="OpenAiClient.StreamStructuredCompletionAsync"/>.
    /// </para>
    /// <para>
    /// Per the R5 task 006 spike, Azure OpenAI streams JSON in property-declaration order with
    /// ~3-8 char per-token granularity; first content event arrives within NFR-01's TTFB ceiling.
    /// </para>
    /// </remarks>
    /// <param name="messages">Conversation messages (system + user prompts).</param>
    /// <param name="jsonSchema">JSON schema the response must conform to (strict mode enforced).</param>
    /// <param name="schemaName">Schema name identifier (e.g., <c>DocumentSummary</c>).</param>
    /// <param name="model">Optional model override; defaults to configured SummarizeModel.</param>
    /// <param name="maxOutputTokens">Optional max-output-tokens override.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    IAsyncEnumerable<string> StreamStructuredCompletionAsync(
        IEnumerable<ChatMessage> messages,
        BinaryData jsonSchema,
        string schemaName,
        string? model = null,
        int? maxOutputTokens = null,
        CancellationToken cancellationToken = default);
}
