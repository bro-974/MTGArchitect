using OpenAI.Chat;

namespace MTGArchitect.AI.Service.Services;

public abstract record AgentChunk;
public record ReasoningAgentChunk(string Text) : AgentChunk;
public record TextAgentChunk(string Text) : AgentChunk;
public record ToolCallAgentChunk(string Id, string Name, string ArgumentsJson) : AgentChunk;
public record DoneAgentChunk(ChatFinishReason? Reason) : AgentChunk;
