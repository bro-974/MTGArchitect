using Grpc.Core;
using Microsoft.Extensions.Configuration;
using MTGArchitect.AI.Service.Services;
using MTGArchitect.RAG.Data.Models;
using MTGArchitect.RAG.Data.Repositories;
using MTGArchitect.RAG.Data.Services;
using NSubstitute;
using OpenAI.Chat;

namespace MTGArchitect.AI.Service.Tests;

[TestFixture]
public class MindServiceHandlerTests
{
    private IChatAgent _chatAgent = null!;
    private ICardSearchService _cardSearchService = null!;
    private ICardEmbeddingRepository _cardEmbeddingRepository = null!;
    private IConfiguration _configuration = null!;
    private MindServiceHandler _handler = null!;
    private IServerStreamWriter<ChatResponseStream> _responseStream = null!;
    private ServerCallContext _serverCallContext = null!;

    [SetUp]
    public void Setup()
    {
        _chatAgent = Substitute.For<IChatAgent>();
        _cardSearchService = Substitute.For<ICardSearchService>();
        _cardEmbeddingRepository = Substitute.For<ICardEmbeddingRepository>();
        _configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AiService:SystemPrompt"] = "You are a helpful MTG assistant.",
                ["AiService:RagSimilarityThreshold"] = "1.0"
            })
            .Build();

        _handler = new MindServiceHandler(_chatAgent, _configuration, _cardSearchService, _cardEmbeddingRepository);

        _responseStream = Substitute.For<IServerStreamWriter<ChatResponseStream>>();
        _serverCallContext = Substitute.For<ServerCallContext>();
        _serverCallContext.CancellationToken.Returns(CancellationToken.None);

        _cardSearchService
            .GetSimilarCardsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding>());
        _cardEmbeddingRepository
            .GetByIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding>());
    }

    [Test]
    public async Task Chat_WhenModelReturnsStop_StreamsAnswerChunksAndExits()
    {
        _chatAgent.StreamAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatCompletionOptions>(), Arg.Any<CancellationToken>())
            .Returns(Chunks(
                new TextAgentChunk("Hello!"),
                new DoneAgentChunk(ChatFinishReason.Stop)
            ));

        await _handler.Chat(new ChatRequest { Prompt = "Hi" }, _responseStream, _serverCallContext);

        await _responseStream.Received(1).WriteAsync(Arg.Is<ChatResponseStream>(r => r.AnswerChunk == "Hello!"));
        _chatAgent.ReceivedWithAnyArgs(1).StreamAsync(default!, default!, default);
    }

    [Test]
    public async Task Chat_WhenModelReturnsToolCall_InvokesCardSearchWithQuery()
    {
        _chatAgent.StreamAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatCompletionOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                Chunks(
                    new ToolCallAgentChunk("id1", "search_cards", "{\"query\":\"counterspell\"}"),
                    new DoneAgentChunk(ChatFinishReason.ToolCalls)
                ),
                Chunks(
                    new TextAgentChunk("Use Counterspell."),
                    new DoneAgentChunk(ChatFinishReason.Stop)
                )
            );

        _cardSearchService
            .GetSimilarCardsAsync("counterspell", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding> { new() { Name = "Counterspell" } });

        await _handler.Chat(new ChatRequest { Prompt = "What counters spells?" }, _responseStream, _serverCallContext);

        await _cardSearchService.Received(1).GetSimilarCardsAsync("counterspell", Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Chat_WhenToolCallExecuted_StreamsToolCallReasoningChunks()
    {
        _chatAgent.StreamAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatCompletionOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                Chunks(
                    new ToolCallAgentChunk("id1", "search_cards", "{\"query\":\"flying creature\"}"),
                    new DoneAgentChunk(ChatFinishReason.ToolCalls)
                ),
                Chunks(
                    new TextAgentChunk("Try Serra Angel."),
                    new DoneAgentChunk(ChatFinishReason.Stop)
                )
            );

        _cardSearchService
            .GetSimilarCardsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding> { new() { Name = "Serra Angel" } });

        await _handler.Chat(new ChatRequest { Prompt = "Good flying creatures?" }, _responseStream, _serverCallContext);

        await _responseStream.Received().WriteAsync(
            Arg.Is<ChatResponseStream>(r => r.ReasoningChunk.Contains("[search_cards:") && r.ReasoningChunk.Contains("flying creature")));
    }

    [Test]
    public async Task Chat_WhenToolCallExecuted_StreamsCardResultsAsReasoningChunk()
    {
        _chatAgent.StreamAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatCompletionOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                Chunks(
                    new ToolCallAgentChunk("id1", "search_cards", "{\"query\":\"burn spell\"}"),
                    new DoneAgentChunk(ChatFinishReason.ToolCalls)
                ),
                Chunks(
                    new DoneAgentChunk(ChatFinishReason.Stop)
                )
            );

        _cardSearchService
            .GetSimilarCardsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding>
            {
                new() { Name = "Lightning Bolt" },
                new() { Name = "Shock" }
            });

        await _handler.Chat(new ChatRequest { Prompt = "Best burn spells?" }, _responseStream, _serverCallContext);

        await _responseStream.Received().WriteAsync(
            Arg.Is<ChatResponseStream>(r => r.ReasoningChunk.Contains("Lightning Bolt") && r.ReasoningChunk.Contains("Shock")));
    }

    [Test]
    public async Task Chat_WhenToolCallExecuted_LoopContinuesUntilStop()
    {
        _chatAgent.StreamAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatCompletionOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                Chunks(new ToolCallAgentChunk("id1", "search_cards", "{\"query\":\"q1\"}"), new DoneAgentChunk(ChatFinishReason.ToolCalls)),
                Chunks(new ToolCallAgentChunk("id2", "search_cards", "{\"query\":\"q2\"}"), new DoneAgentChunk(ChatFinishReason.ToolCalls)),
                Chunks(new TextAgentChunk("Done."), new DoneAgentChunk(ChatFinishReason.Stop))
            );

        _cardSearchService
            .GetSimilarCardsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardEmbedding>());

        await _handler.Chat(new ChatRequest { Prompt = "Multi-tool test" }, _responseStream, _serverCallContext);

        _chatAgent.ReceivedWithAnyArgs(3).StreamAsync(default!, default!, default);
        // 2 tool-call searches (q1, q2) + 1 initial RAG call = 3 total
        await _cardSearchService.Received(2).GetSimilarCardsAsync(
            Arg.Is<string>(s => s == "q1" || s == "q2"),
            Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    private static async IAsyncEnumerable<AgentChunk> Chunks(params AgentChunk[] chunks)
    {
        foreach (var chunk in chunks)
            yield return chunk;
        await Task.CompletedTask;
    }
}
