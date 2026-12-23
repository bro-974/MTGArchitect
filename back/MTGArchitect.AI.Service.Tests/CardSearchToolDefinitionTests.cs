using MTGArchitect.AI.Service.Tools;
using System.Text.Json;

namespace MTGArchitect.AI.Service.Tests;

[TestFixture]
public class CardSearchToolDefinitionTests
{
    [Test]
    public void SearchCards_HasCorrectFunctionName()
    {
        Assert.That(CardSearchToolDefinition.SearchCards.FunctionName, Is.EqualTo("search_cards"));
    }

    [Test]
    public void SearchCards_HasDescription()
    {
        Assert.That(CardSearchToolDefinition.SearchCards.FunctionDescription, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void SearchCards_ParametersIncludeQueryProperty()
    {
        var json = CardSearchToolDefinition.SearchCards.FunctionParameters?.ToString();
        Assert.That(json, Is.Not.Null);
        var doc = JsonDocument.Parse(json!);
        Assert.That(doc.RootElement.GetProperty("properties").TryGetProperty("query", out _), Is.True);
    }

    [Test]
    public void SearchCards_QueryIsRequired()
    {
        var json = CardSearchToolDefinition.SearchCards.FunctionParameters?.ToString();
        var doc = JsonDocument.Parse(json!);
        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.That(required, Contains.Item("query"));
    }
}
