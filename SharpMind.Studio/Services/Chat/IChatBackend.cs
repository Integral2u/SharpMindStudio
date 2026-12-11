using SharpMind.Inference.Agent;
using SharpMind.Inference.Chat;
using SharpMind.Studio.Core.Chat;

namespace SharpMind.Studio.Services.Chat;

/// <summary>
/// A provider-specific chat turn. The service owns the transcript, streaming
/// state and persistence; the backend owns transport, protocol parsing and any
/// provider tool loop. Adding a provider is one implementation plus a DI entry.
/// </summary>
public interface IChatBackend
{
    /// <summary>Stable provider key stored on the chat document.</summary>
    string Provider { get; }

    /// <summary>Null when the backend can run; otherwise a user-facing reason.</summary>
    string? Validate(ChatSessionDocument document);

    Task RunTurnAsync(ChatBackendContext context, CancellationToken cancellationToken);
}

/// <summary>Everything a backend needs for one assistant turn.</summary>
public sealed class ChatBackendContext
{
    public required ChatSessionDocument Document { get; init; }

    /// <summary>The empty assistant row already appended to the transcript.</summary>
    public required ChatMessage Assistant { get; init; }

    public required string UserText { get; init; }

    /// <summary>
    /// The tool/agent builder for this turn. Work mode adds file, web and skill
    /// tools; chat still gets <c>delegate</c> and <c>spawn_agent</c>.
    /// </summary>
    public IAgentBuilder? Agent { get; init; }

    /// <summary>
    /// False for Company runs: their tools are jailed to the company workspace
    /// and must not be re-checked against the current Work project.
    /// </summary>
    public bool UseWorkToolGate { get; init; } = true;

    /// <summary>
    /// Optional cap on tool calls in a single turn. When reached, the next round
    /// disables tools and asks the model to produce its final answer.
    /// </summary>
    public int? MaxToolCalls { get; init; }

    public required Action<string> SetStatus { get; init; }

    /// <summary>
    /// Optional observer for the visible parts of the agent loop: assistant text,
    /// reasoning, tool calls and tool results. Chat ignores it; Company stores it.
    /// </summary>
    public Action<ChatTranscriptEvent>? Transcript { get; init; }

    public required Action Notify { get; init; }
}

/// <summary>One visible event from the provider tool loop.</summary>
public sealed record ChatTranscriptEvent
{
    public string Kind { get; init; } = "assistant";
    public string? Name { get; init; }
    public string? Body { get; init; }
    public string? Reasoning { get; init; }
    public int Turn { get; init; }
    public bool Partial { get; init; }
}
