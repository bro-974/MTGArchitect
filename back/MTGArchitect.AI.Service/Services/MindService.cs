using Grpc.Core;
using MTGArchitect.AI.Service.Tools;
using MTGArchitect.RAG.Data.Repositories;
using MTGArchitect.RAG.Data.Services;
using OpenAI.Chat;
using System.Text;
using System.Text.Json;

namespace MTGArchitect.AI.Service.Services;

public class MindServiceHandler(
    IChatAgent chatAgent,
    IConfiguration configuration,
    ICardSearchService cardSearchService,
    ICardEmbeddingRepository cardEmbeddingRepository) : MindService.MindServiceBase
{
    private static readonly ChatCompletionOptions ToolOptions = new()
    {
        Tools = { CardSearchToolDefinition.SearchCards },
        ToolChoice = ChatToolChoice.CreateAutoChoice()
    };

    public override async Task Chat(
        ChatRequest request,
        IServerStreamWriter<ChatResponseStream> responseStream,
        ServerCallContext context)
    {
        var messages = new List<ChatMessage>();

        // 1. Main system prompt with format substitution
        var systemPromptTemplate = configuration["AiService:SystemPrompt"] ?? string.Empty;
        var format = string.IsNullOrEmpty(request.Format) ? "Custom" : request.Format;
        messages.Add(new SystemChatMessage(systemPromptTemplate.Replace("{{format}}", format)));

        // 2. Deck context — batch-fetch embeddings by ScryfallId for enriched card lines
        if (request.DeckCards.Count > 0)
        {
            var ids = request.DeckCards
                .Where(c => Guid.TryParse(c.ScryfallId, out _))
                .Select(c => Guid.Parse(c.ScryfallId))
                .ToList();

            var embeddings = await cardEmbeddingRepository.GetByIdsAsync(ids, context.CancellationToken);
            var embeddingMap = embeddings.ToDictionary(e => e.ScryfallId);

            var mainLines = new List<string>();
            var sideLines = new List<string>();

            foreach (var card in request.DeckCards)
            {
                string line;
                if (Guid.TryParse(card.ScryfallId, out var guid) && embeddingMap.TryGetValue(guid, out var emb))
                    line = $"{card.Quantity}x {emb.Name} ({emb.TypeLine}) {string.Join("", emb.Colors)} — CMC {emb.ManaValue} | {emb.OracleText}";
                else
                    line = $"{card.Quantity}x {card.Name}";

                if (card.IsSideBoard) sideLines.Add(line);
                else mainLines.Add(line);
            }

            var sb = new StringBuilder();
            sb.AppendJoin('\n', mainLines);
            if (sideLines.Count > 0)
            {
                sb.Append("\n---Sideboard---\n");
                sb.AppendJoin('\n', sideLines);
            }

            messages.Add(new SystemChatMessage($"The user is playing the following deck:\n{sb}"));
        }

        // 3. RAG: inject relevant cards found from the database
        var ragCards = await cardSearchService.GetSimilarCardsAsync(request.Prompt, limit: 5, context.CancellationToken);
        if (ragCards.Count > 0)
        {
            var cardContext = string.Join("\n\n", ragCards.Select(c =>
                $"**{c.Name}** ({c.TypeLine}) — {string.Join("", c.Colors)} — CMC {c.ManaValue}\nOracle: {c.OracleText}"));
            messages.Add(new SystemChatMessage(
                $"The following cards are suggestions found in the database based on your query, " +
                $"they are NOT necessarily in the user's current deck:\n{cardContext}"));
        }

        // 4. Conversation history
        foreach (var turn in request.History)
        {
            messages.Add(new UserChatMessage(turn.UserPrompt));
            messages.Add(new AssistantChatMessage(turn.Answer));
        }

        // 5. Current prompt
        messages.Add(new UserChatMessage(request.Prompt));

        // 6. Tool-calling loop — continues until the model signals Stop
        while (true)
        {
            ToolCallAgentChunk? pendingToolCall = null;

            await foreach (var chunk in chatAgent.StreamAsync(messages, ToolOptions, context.CancellationToken))
            {
                switch (chunk)
                {
                    case ReasoningAgentChunk r:
                        await responseStream.WriteAsync(new ChatResponseStream { ReasoningChunk = r.Text });
                        break;

                    case TextAgentChunk t:
                        await responseStream.WriteAsync(new ChatResponseStream { AnswerChunk = t.Text });
                        break;

                    case ToolCallAgentChunk tc:
                        pendingToolCall = tc;
                        break;

                    case DoneAgentChunk done when done.Reason != ChatFinishReason.ToolCalls:
                        return;
                }
            }

            if (pendingToolCall is null)
                return;

            await ExecuteToolCallAsync(pendingToolCall, messages, responseStream, context.CancellationToken);
        }
    }

    private async Task ExecuteToolCallAsync(
        ToolCallAgentChunk toolCall,
        List<ChatMessage> messages,
        IServerStreamWriter<ChatResponseStream> responseStream,
        CancellationToken ct)
    {
        var query = ExtractQuery(toolCall.ArgumentsJson);

        await responseStream.WriteAsync(new ChatResponseStream
        {
            ReasoningChunk = $"[search_cards: \"{query}\"]"
        });

        var results = await cardSearchService.GetSimilarCardsAsync(query, ct: ct);
        var cardNames = results.Select(c => c.Name).ToList();

        await responseStream.WriteAsync(new ChatResponseStream
        {
            ReasoningChunk = $"→ {string.Join(", ", cardNames.DefaultIfEmpty("no results"))}"
        });

        // Append the assistant tool call + tool result to the conversation
        var assistantMsg = new AssistantChatMessage(string.Empty);
        assistantMsg.ToolCalls.Add(ChatToolCall.CreateFunctionToolCall(
            toolCall.Id, toolCall.Name, BinaryData.FromString(toolCall.ArgumentsJson)));
        messages.Add(assistantMsg);

        var resultText = cardNames.Count > 0
            ? string.Join("\n", results.Select(c => $"- **{c.Name}** ({c.TypeLine}): {c.OracleText}"))
            : "No cards found.";

        messages.Add(new ToolChatMessage(toolCall.Id, resultText));
    }

    private static string ExtractQuery(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.TryGetProperty("query", out var q))
                return q.GetString() ?? string.Empty;
        }
        catch { /* non-fatal */ }
        return argumentsJson;
    }
}
