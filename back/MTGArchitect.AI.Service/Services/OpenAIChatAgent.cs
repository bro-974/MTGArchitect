using MTGArchitect.AI.Service.Tools;
using OpenAI.Chat;
using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;

namespace MTGArchitect.AI.Service.Services;

public class OpenAIChatAgent(ChatClient chatClient) : IChatAgent
{
    public async IAsyncEnumerable<AgentChunk> StreamAsync(
        IEnumerable<ChatMessage> messages,
        ChatCompletionOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        // Accumulate tool call deltas across streaming updates
        string? toolCallId = null;
        string? toolCallName = null;
        var toolCallArgs = new StringBuilder();
        ChatFinishReason? finishReason = null;

        await foreach (var update in chatClient.CompleteChatStreamingAsync(messages, options, ct))
        {
            finishReason = update.FinishReason ?? finishReason;

            var reasoning = ExtractReasoningContent(update);
            if (!string.IsNullOrEmpty(reasoning))
                yield return new ReasoningAgentChunk(reasoning);

            foreach (var part in update.ContentUpdate)
            {
                if (!string.IsNullOrEmpty(part.Text))
                    yield return new TextAgentChunk(part.Text);
            }

            foreach (var toolUpdate in update.ToolCallUpdates)
            {
                toolCallId ??= toolUpdate.ToolCallId;
                toolCallName ??= toolUpdate.FunctionName;
                if (toolUpdate.FunctionArgumentsUpdate is { } argsUpdate)
                    toolCallArgs.Append(argsUpdate);
            }
        }

        if (finishReason == ChatFinishReason.ToolCalls && toolCallId != null && toolCallName != null)
            yield return new ToolCallAgentChunk(toolCallId, toolCallName, toolCallArgs.ToString());

        yield return new DoneAgentChunk(finishReason);
    }

    // reasoning_content is a DeepSeek-specific non-standard field — not exposed by the OpenAI SDK
    private static string? ExtractReasoningContent(StreamingChatCompletionUpdate update)
    {
        try
        {
            var raw = ModelReaderWriter.Write(update, ModelReaderWriterOptions.Json);
            using var doc = JsonDocument.Parse(raw.ToMemory());
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var delta = choices[0].GetProperty("delta");
                if (delta.TryGetProperty("reasoning_content", out var rc))
                    return rc.GetString();
            }
        }
        catch { /* non-fatal */ }
        return null;
    }
}
