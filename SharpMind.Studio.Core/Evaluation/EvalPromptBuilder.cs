using SharpMind.Inference.Chat;
using SharpMind.Inference.Chat.PromptFormatters;
using SharpMind.Model.Format;
using SharpMind.Tokenization;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>Builds prompts for evaluation items using either the model's chat template or raw completion text.</summary>
public static class EvalPromptBuilder
{
    private static readonly HashSet<string> Roles =
        new(["system", "user", "assistant", "agent", "tool"], StringComparer.OrdinalIgnoreCase);

    public static bool IsKnownRole(string? role) =>
        role is not null && Roles.Contains(role.Trim());

    /// <summary>Renders an item's system prompt/messages as the exact string fed to the model.</summary>
    public static string Build(
        EvalDataItem item,
        EvalSuiteDefaults defaults,
        EvalTaskDefinition task,
        Tokenizer tokenizer,
        ModelMetaData meta,
        bool addBos,
        out IChatPromptFormatter? formatter)
    {
        formatter = null;
        string format = (task.Format ?? defaults.Format).Trim().ToLowerInvariant();
        string? system = item.System ?? task.System ?? defaults.System;

        if (format == "completion")
        {
            if (!string.IsNullOrWhiteSpace(system))
                return system.TrimEnd() + "\n\n" + (item.Prompt ?? "");
            return item.Prompt ?? "";
        }

        formatter = ChatPromptFormatterFactory.Create(meta, tokenizer);
        var history = new List<ChatMessage>();
        if (item.Messages is { Count: > 0 })
        {
            bool hasSystemMessage = item.Messages.Any(message =>
                message.Role.Equals("system", StringComparison.OrdinalIgnoreCase));
            if (!hasSystemMessage && !string.IsNullOrWhiteSpace(system))
                history.Add(ChatMessage.System(system));
            foreach (EvalChatMessage message in item.Messages)
                history.Add(ToChatMessage(message));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(system))
                history.Add(ChatMessage.System(system));
            history.Add(ChatMessage.User(item.Prompt ?? ""));
        }

        bool enableThinking = task.EnableThinking ?? defaults.EnableThinking;
        string text = formatter.Format(history, tokenizer, addBos, enableThinking);
        if (formatter is JinjaTemplateFormatter { LastErrors: { Count: > 0 } errors })
            throw new InvalidDataException(
                $"Chat template failed for item '{item.ResolvedId}': {string.Join("; ", errors.Take(3))}");
        return text;
    }

    private static ChatMessage ToChatMessage(EvalChatMessage message)
    {
        string role = message.Role.Trim().ToLowerInvariant();
        return role switch
        {
            "system" => ChatMessage.System(message.Content),
            "user" => ChatMessage.User(message.Content),
            "assistant" or "agent" => ChatMessage.Agent(message.Content),
            "tool" => new ChatMessage { Role = ChatRole.Tool, Content = message.Content },
            _ => throw new InvalidDataException($"Unknown eval message role '{message.Role}'."),
        };
    }
}
