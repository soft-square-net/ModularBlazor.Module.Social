namespace soft.square.net.WebApi.Modules.Social.Core.Rules;

/// <summary>What a rule looks at in a published story (from Content's <c>content.post-published.v1</c>).</summary>
/// <param name="UnitPath">The section: the story's unit path in the organization tree (<c>/org/news/sports</c>).</param>
public sealed record StoryFacts(string StoryId, IReadOnlyList<string> Languages, IReadOnlyList<string> Categories, string? UnitPath, string? PostKind);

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
    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Version { get; private set; }

    public IReadOnlyList<string> CultureList => Split(Cultures);
    public IReadOnlyList<string> SectionList => Split(SectionPaths);
    public IReadOnlyList<string> CategoryList => Split(CategoryIds);

    public static SocialRule Create(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, string by, DateTimeOffset now, bool requiresApproval = true, bool authorMayApprove = false)
    {
        var rule = new SocialRule { Id = Guid.NewGuid(), CreatedBy = by, CreatedAt = now };
        rule.Apply(name, accountId, enabled, cultures, sections, categories, template, now);
        rule.RequiresApproval = requiresApproval;
        rule.AuthorMayApprove = authorMayApprove;
        return rule;
    }

    public void Update(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, DateTimeOffset now, bool requiresApproval = true, bool authorMayApprove = false)
    {
        Apply(name, accountId, enabled, cultures, sections, categories, template, now);
        RequiresApproval = requiresApproval;
        AuthorMayApprove = authorMayApprove;
        Version++;
    }

    private void Apply(string name, Guid accountId, bool enabled, IEnumerable<string>? cultures, IEnumerable<string>? sections,
        IEnumerable<string>? categories, string? template, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameLength) throw new DomainException($"A rule needs a name of at most {NameLength} characters.");
        template = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template.Trim();
        if (template.Length > TemplateLength) throw new DomainException($"The template is at most {TemplateLength} characters.");
        if (!template.Contains("{title}", StringComparison.Ordinal)) throw new DomainException("The template must contain {title}.");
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
        if (!Enabled) return false;
        var sections = SectionList;
        if (sections.Count > 0 && (story.UnitPath is not { Length: > 0 } path || !sections.Any(s => IsUnder(path, s)))) return false;
        var categories = CategoryList;
        return categories.Count == 0 || story.Categories.Any(c => categories.Contains(c, StringComparer.Ordinal));
    }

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
