using OpenAI.Chat;
using System.ClientModel.Primitives;

namespace MTGArchitect.AI.Service.Tools;

public static class CardSearchToolDefinition
{
    public static readonly ChatTool SearchCards = ChatTool.CreateFunctionTool(
        functionName: "search_cards",
        functionDescription: "Search the MTG card database for cards matching a description, mechanic, or name.",
        functionParameters: BinaryData.FromObjectAsJson(new
        {
            type = "object",
            properties = new
            {
                query = new { type = "string", description = "The search query describing cards to find" }
            },
            required = new[] { "query" }
        })
    );
}
