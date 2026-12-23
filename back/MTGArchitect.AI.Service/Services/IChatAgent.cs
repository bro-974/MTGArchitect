using OpenAI.Chat;

namespace MTGArchitect.AI.Service.Services;

public interface IChatAgent
{
    IAsyncEnumerable<AgentChunk> StreamAsync(
        IEnumerable<ChatMessage> messages,
        ChatCompletionOptions options,
        CancellationToken ct = default);
}
