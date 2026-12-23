namespace soft.square.net.WebApi.Modules.Social.Core.Rules;

/// <summary>What a rule looks at in a published story (from Content's <c>content.post-published.v1</c>).</summary>
/// <param name="UnitPath">The section: the story's unit path in the organization tree (<c>/org/news/sports</c>).</param>
public sealed record StoryFacts(string StoryId, IReadOnlyList<string> Languages, IReadOnlyList<string> Categories, string? UnitPath, string? PostKind);

/// <summary>What a tournament rule looks at in a recorded result (from Tournament's <c>tournament.result-recorded.v1</c>).</summary>
public sealed record MatchFacts(int TournamentId, int MatchId);

/// <summary>The kinds of rule: what starts its drafts.</summary>
public static class RuleSources
{
    /// <summary>A story published in Content (the default; every rule before tournaments was this).</summary>
    public const string Story = "story";
    /// <summary>A result recorded in Module.Tournament: the draft says the final score.</summary>
    public const string Tournament = "tournament";
    public const int Length = 20;
    public static bool IsKnown(string? source) => source is Story or Tournament;
}

/// <summary>
/// "Stories like this go to that account, in that language": which published stories (by language, section and category) a
/// rule turns into a <b>draft</b> for one account, and the text template of the draft. A rule never sends anything: a person
/// sends, edits, schedules or cancels the draft (S3 adds approval and the choice to post by itself).
/// </summary>
public sealed class SocialRule : AggregateRoot<Guid>, ITenantOwned
{
    public const int NameLength = 100;
    public const int ListLength = 1000;
    public const int TemplateLength = 500;
    public const string DefaultTemplate = "{title}";
    /// <summary>The default text of a tournament rule: <c>{home}</c> and <c>{away}</c> are the team names, <c>{score}</c> the final score.</summary>
    public const string DefaultTournamentTemplate = "{home} {score} {away}";

    private SocialRule() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Name { get; private set; } = "";
    public bool Enabled { get; private set; }
    public Guid AccountId { get; private set; }
    /// <summary>Languages the account takes, in order of preference (<c>ar,en</c>); empty: the story's first language.</summary>
    public string Cultures { get; private set; } = "";
    /// <summary>Sections: unit paths; a story matches when its unit path is one of them or below it. Empty: any section.</summary>
    public string SectionPaths { get; private set; } = "";
    /// <summary>Category ids; a story matches when it has one of them. Empty: any category.</summary>
    public string CategoryIds { get; private set; } = "";
    /// <summary>The draft's text: <c>{title}</c> is the story's title (right-to-left safe). The link is added by the network.</summary>
    public string TextTemplate { get; private set; } = DefaultTemplate;
    /// <summary>The drafts of this rule must be approved before they can be sent (default on).</summary>
    public bool RequiresApproval { get; private set; } = true;
    /// <summary>Whether the person who submitted a draft may also approve it (default no).</summary>
    public bool AuthorMayApprove { get; private set; }
    /// <summary>What starts the rule's drafts (<see cref="RuleSources"/>): a published story (default) or a recorded match result.</summary>
    public string Source { get; private set; } = RuleSources.Story;
    /// <summary>A tournament rule's one tournament (never empty for that source, so there is no "all tournaments" rule); null for a story rule.</summary>
    public int? TournamentId { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Version { get; private set; }

    public IReadOnlyList<string> CultureList => Split(Cultures);
    public IReadOnlyList<string> SectionList => Split(SectionPaths);
    public IReadOnlyList<string> CategoryList => Split(CategoryIds);

    public static SocialRule Create(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, string by, DateTimeOffset now, bool requiresApproval = true, bool authorMayApprove = false,
        string? source = null, int? tournamentId = null)
    {
        var rule = new SocialRule { Id = Guid.NewGuid(), CreatedBy = by, CreatedAt = now };
        rule.Apply(name, accountId, enabled, cultures, sections, categories, template, now, source, tournamentId);
        rule.RequiresApproval = requiresApproval;
        rule.AuthorMayApprove = authorMayApprove;
        return rule;
    }

    public void Update(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, DateTimeOffset now, bool requiresApproval = true, bool authorMayApprove = false,
        string? source = null, int? tournamentId = null)
    {
        Apply(name, accountId, enabled, cultures, sections, categories, template, now, source, tournamentId);
        RequiresApproval = requiresApproval;
        AuthorMayApprove = authorMayApprove;
        Version++;
    }

    private void Apply(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, DateTimeOffset now, string? source, int? tournamentId)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameLength) throw new DomainException($"A rule needs a name of at most {NameLength} characters.");
        source = string.IsNullOrWhiteSpace(source) ? RuleSources.Story : source.Trim().ToLowerInvariant();
        if (!RuleSources.IsKnown(source)) throw new DomainException("The rule's source is a story or a tournament.");
        var tournament = source == RuleSources.Tournament;
        if (tournament && tournamentId is not > 0) throw new DomainException("A tournament rule needs its tournament: there is no rule for all tournaments.");
        if (!tournament && tournamentId is not null) throw new DomainException("Only a tournament rule has a tournament.");
        template = string.IsNullOrWhiteSpace(template) ? (tournament ? DefaultTournamentTemplate : DefaultTemplate) : template.Trim();
        if (template.Length > TemplateLength) throw new DomainException($"The template is at most {TemplateLength} characters.");
        if (!tournament && !template.Contains("{title}", StringComparison.Ordinal)) throw new DomainException("The template must contain {title}.");
        if (tournament && !template.Contains("{score}", StringComparison.Ordinal)) throw new DomainException("The template must contain {score}.");
        Source = source;
        TournamentId = tournament ? tournamentId : null;
        if (tournament) { sections = null; categories = null; } // a result has neither
        Name = name.Trim();
        AccountId = accountId;
        Enabled = enabled;
        Cultures = Join(cultures?.Select(c => c.Trim().ToLowerInvariant()));
        SectionPaths = Join(sections?.Select(p => NormalizePath(p)));
        CategoryIds = Join(categories);
        TextTemplate = template;
        UpdatedAt = now;
    }

    /// <summary>Whether a story is one of this rule's (its section and category; the language is <see cref="PickCulture"/>).</summary>
    public bool Matches(StoryFacts story)
    {
        if (!Enabled || Source != RuleSources.Story) return false;
        var sections = SectionList;
        if (sections.Count > 0 && (story.UnitPath is not { Length: > 0 } path || !sections.Any(s => IsUnder(path, s)))) return false;
        var categories = CategoryList;
        return categories.Count == 0 || story.Categories.Any(c => categories.Contains(c, StringComparer.Ordinal));
    }

    /// <summary>Whether a recorded result is one of this rule's: it is on, a tournament rule, and the result is of the rule's tournament.</summary>
    public bool Matches(MatchFacts match) => Enabled && Source == RuleSources.Tournament && TournamentId == match.TournamentId;

    /// <summary>The language a tournament rule posts in: its first language, or Arabic.</summary>
    public string TournamentCulture => CultureList.FirstOrDefault() ?? "ar";

    /// <summary>The language this rule posts the story in, or null when the story has none of the rule's languages.</summary>
    public string? PickCulture(IReadOnlyList<string> storyLanguages)
    {
        var offered = storyLanguages.Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length > 0).ToList();
        var wanted = CultureList;
        if (wanted.Count == 0) return offered.FirstOrDefault();
        return wanted.FirstOrDefault(offered.Contains);
    }

    /// <summary>Whole path segments: <c>/org/news</c> contains <c>/org/news/sports</c> but not <c>/org/newsroom</c>.</summary>
    public static bool IsUnder(string path, string section) =>
        string.Equals(path, section, StringComparison.OrdinalIgnoreCase) || path.StartsWith(section + "/", StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string path)
    {
        var p = path.Trim().TrimEnd('/');
        return p.Length == 0 ? "" : p.StartsWith('/') ? p : "/" + p;
    }

    private static string Join(IEnumerable<string>? values)
    {
        var joined = string.Join(',', (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0 && !v.Contains(',')).Distinct(StringComparer.OrdinalIgnoreCase));
        if (joined.Length > ListLength) throw new DomainException($"A list is at most {ListLength} characters.");
        return joined;
    }

    private static IReadOnlyList<string> Split(string value) => value.Length == 0 ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries);
}

public sealed class RuleByIdSpec : SingleResultSpecification<SocialRule>
{
    public RuleByIdSpec(Guid id) => Query.Where(r => r.Id == id);
}

/// <summary>The rules (untracked), enabled ones only when asked, by name.</summary>
public sealed class RulesListSpec : Specification<SocialRule>
{
    public RulesListSpec(bool enabledOnly = false)
    {
        if (enabledOnly) Query.Where(r => r.Enabled);
        Query.OrderBy(r => r.Name).AsNoTracking();
    }
}
