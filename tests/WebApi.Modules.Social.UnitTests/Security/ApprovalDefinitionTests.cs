using System.Text.Json;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using System.Text.RegularExpressions;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Modules.Social.Web.Workflow;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Security;

/// <summary>
/// The shipped Elsa definition against what the module declares and what the S3 code sends and answers. It is only read as
/// JSON here: no Elsa engine runs it (see the README).
/// </summary>
public class ApprovalDefinitionTests
{
    private static readonly JsonElement Definition = Load();
    private static readonly Regex Arabic = new("[\u0600-\u06FF]");

    private static JsonElement Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, ApprovalDeclaration.DefinitionFile);
        Assert.True(File.Exists(path), $"The definition is not copied next to the assembly: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static JsonElement Step(string id) =>
        Definition.GetProperty("root").GetProperty("activities").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);

    private static string Literal(JsonElement step, string property) => step.GetProperty(property).GetProperty("expression").GetProperty("value").GetString()!;

    [Fact]
    public void The_manifest_ships_the_file_and_the_name_is_the_one_the_code_answers_with()
    {
        var declared = ApprovalDeclaration.Build();
        Assert.Equal([ApprovalDeclaration.DefinitionFile], declared.DefaultWorkflows);
        Assert.Equal("social-post-approval", Definition.GetProperty("definitionId").GetString());
        Assert.Equal(new SocialOptions().Approval.Definition, Definition.GetProperty("definitionId").GetString());
        Assert.Equal(2, Definition.GetProperty("version").GetInt32());
        Assert.StartsWith("Workflows/", ApprovalDeclaration.DefinitionFile);
        Assert.EndsWith(".v2.json", ApprovalDeclaration.DefinitionFile); // a released file never changes: the next is .v3
    }

    [Fact]
    public void The_steps_are_the_declared_actions_with_the_declared_outcomes_as_ports()
    {
        var declared = ApprovalDeclaration.Build();
        var activities = Definition.GetProperty("root").GetProperty("activities").EnumerateArray().ToList();
        var providerSteps = activities.Where(a => a.GetProperty("type").GetString()!.StartsWith("SoftSquare.Providers.Actions.")).ToList();
        Assert.Equal(declared.Actions.Select(a => $"SoftSquare.Providers.Actions.{ApprovalWorkflows.Module}.{a.Key}").Order(),
            providerSteps.Select(a => a.GetProperty("type").GetString()!).Order());
        // The start event starts this run itself: no signal step is needed, and none is declared.
        Assert.DoesNotContain(activities, a => a.GetProperty("type").GetString()!.Contains(".Signals."));

        var connections = Definition.GetProperty("root").GetProperty("connections").EnumerateArray().ToList();
        foreach (var action in declared.Actions)
        {
            var step = Step(action.Key);
            // Approving is decided by the first question; rejecting by the second, which asks why.
            Assert.Equal(action.Key == ApprovalWorkflows.Reject ? "reason" : "ask", Literal(step, "decisionStep"));
            Assert.Equal(action.Key, Literal(step, "decisionChoice"));
            foreach (var outcome in action.Outcomes)
                Assert.Contains(connections, c => c.GetProperty("source").GetProperty("activity").GetString() == action.Key
                    && c.GetProperty("source").GetProperty("port").GetString() == outcome.Key);
        }
    }

    [Fact]
    public void The_question_asks_the_approvers_of_the_approve_action_and_offers_exactly_the_two_actions()
    {
        var declared = ApprovalDeclaration.Build();
        var ask = Step("ask");
        Assert.Equal("Platform.AskUser", ask.GetProperty("type").GetString());
        var approve = declared.Actions.Single(a => a.Key == ApprovalWorkflows.Approve);
        Assert.Equal(approve.Key, Literal(ask, "approversOf"));
        Assert.NotNull(approve.ApproversPath);
        Assert.Equal(["approve", "reject"], JsonSerializer.Deserialize<string[]>(Literal(ask, "choices"))!);
        var labels = JsonDocument.Parse(Literal(ask, "choiceLabels")).RootElement;
        foreach (var choice in new[] { "approve", "reject" })
            Assert.Matches(Arabic, labels.GetProperty(choice).GetProperty("ar").GetString()!);
        // Approve goes straight to its action; reject asks for the reason first, and that answer goes to its action.
        var connections = Definition.GetProperty("root").GetProperty("connections").EnumerateArray()
            .Select(c => (From: c.GetProperty("source").GetProperty("activity").GetString(), Port: c.GetProperty("source").GetProperty("port").GetString(),
                To: c.GetProperty("target").GetProperty("activity").GetString())).ToList();
        Assert.Contains(("ask", "approve", "approve"), connections);
        Assert.Contains(("ask", "reject", "reason"), connections);
        Assert.Contains(("reason", "reject", "reject"), connections);
        Assert.Equal(approve.Key, Literal(Step("reason"), "approversOf"));
        Assert.Equal(["reject"], JsonSerializer.Deserialize<string[]>(Literal(Step("reason"), "choices"))!);
        // Both actions are decided by the same permission as the approvers' rule, so one person's answer fits both.
        Assert.All(declared.Actions, a => Assert.Equal(SocialPermissions.PostsApprove, a.DecisionPermission));
    }

    [Fact]
    public void The_rejection_takes_the_reason_the_approver_types_in_the_question()
    {
        var reject = ApprovalDeclaration.Build().Actions.Single(a => a.Key == ApprovalWorkflows.Reject);
        var declared = reject.InputSchema!.Value;
        Assert.Contains("reason", declared.GetProperty("required").EnumerateArray().Select(e => e.GetString()));

        // The second question asks for the same field, with the same limits, and requires it, so the dialog does not allow an empty one.
        var asked = JsonDocument.Parse(Literal(Step("reason"), "fieldsSchema")).RootElement;
        Assert.Contains("reason", asked.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        var field = asked.GetProperty("properties").GetProperty("reason");
        var declaredField = declared.GetProperty("properties").GetProperty("reason");
        Assert.Equal("string", field.GetProperty("type").GetString());
        Assert.Equal(declaredField.GetProperty("minLength").GetInt32(), field.GetProperty("minLength").GetInt32());
        Assert.Equal(declaredField.GetProperty("maxLength").GetInt32(), field.GetProperty("maxLength").GetInt32());
        Assert.Equal(SocialPost.ReasonLength, field.GetProperty("maxLength").GetInt32());
        Assert.Matches(Arabic, field.GetProperty("x-titles").GetProperty("ar").GetString()!);
        Assert.Equal(["reason"], asked.GetProperty("properties").EnumerateObject().Select(p => p.Name));

        // The reject step writes nothing itself: the engine fills the input from the answer of the named question, by name.
        var step = Step("reject");
        Assert.Equal("", Literal(step, "in:reason"));
        Assert.Equal("reason", Literal(step, "decisionStep"));
        Assert.Equal("reject", Literal(step, "decisionChoice"));
    }

    [Fact]
    public void Approving_asks_for_no_reason_and_the_question_text_mentions_it_in_both_languages()
    {
        // The dialog requires a required field whatever the choice, so the first question has no field at all.
        Assert.False(Step("ask").TryGetProperty("fieldsSchema", out _));
        Assert.False(Step("approve").TryGetProperty("in:reason", out _));
        Assert.Contains("reason", Literal(Step("ask"), "message"));
        Assert.Matches("السبب", Literal(Step("ask"), "messageAr"));
    }

    [Fact]
    public void The_texts_are_in_English_and_Arabic_and_the_flow_is_closed()
    {
        foreach (var question in new[] { Step("ask"), Step("reason") })
        {
            Assert.Matches(Arabic, Literal(question, "titleAr"));
            Assert.Matches(Arabic, Literal(question, "messageAr"));
            Assert.DoesNotMatch(Arabic, Literal(question, "title"));
            Assert.DoesNotMatch(Arabic, Literal(question, "message"));
        }
        // Every step is reached from the start, and each path ends in a Finish.
        var activities = Definition.GetProperty("root").GetProperty("activities").EnumerateArray().Select(a => a.GetProperty("id").GetString()!).ToHashSet();
        var edges = Definition.GetProperty("root").GetProperty("connections").EnumerateArray()
            .Select(c => (From: c.GetProperty("source").GetProperty("activity").GetString()!, To: c.GetProperty("target").GetProperty("activity").GetString()!)).ToList();
        Assert.All(edges, e => { Assert.Contains(e.From, activities); Assert.Contains(e.To, activities); });
        var reached = new HashSet<string> { "start" };
        for (var grew = true; grew;) grew = edges.Where(e => reached.Contains(e.From)).Any(e => reached.Add(e.To));
        Assert.Equal(activities, reached);
        Assert.All(activities.Where(a => a.EndsWith("-end")), a => Assert.Equal("Elsa.Finish", Step(a).GetProperty("type").GetString()));
        Assert.All(edges.Where(e => !edges.Any(o => o.From == e.To)), e => Assert.EndsWith("-end", e.To));
    }
}

/// <summary>The scope the approvers are looked for in must be written the way Organization writes its grants.</summary>
public class UnitScopeFormatTests
{
    [Fact]
    public void A_posts_area_and_scope_are_the_unit_scope_Organization_writes()
    {
        var unit = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var post = soft.square.net.WebApi.Modules.Social.Core.Posts.SocialPost.VideoDraft("story1", "ar", Guid.NewGuid(), "d", "https://news.test/a", "user-1", null,
            DateTimeOffset.UtcNow, true, false, unit);
        Assert.Equal(soft.square.net.Organization.Contracts.UnitScopes.Of(unit), post.Area);
        Assert.Equal([soft.square.net.Organization.Contracts.UnitScopes.Of(unit)], post.Scopes);
        Assert.DoesNotContain('-', post.Area);
    }
}
