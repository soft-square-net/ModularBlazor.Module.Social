using System.Text.Json;
using System.Text.RegularExpressions;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Content;

/// <summary>Arabic is the default language: every text the client pages show has its Arabic entry.</summary>
public partial class ArabicTextsTests
{
    private static string ClientFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Module.Social"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "Module.Social");
    }

    [GeneratedRegex("""\bL\["((?:[^"\\]|\\.)*)"\]""")]
    private static partial Regex Key();

    [GeneratedRegex("""=> "([^"]+)",""")]
    private static partial Regex MissingFieldText();

    [Fact]
    public void Every_text_of_the_pages_has_an_arabic_entry()
    {
        var folder = ClientFolder();
        using var ar = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "i18n", "ar.json")));
        var have = ar.RootElement.EnumerateObject().Where(p => !p.Name.StartsWith('$')).ToDictionary(p => p.Name, p => p.Value.GetString());

        var keys = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor") || f.EndsWith(".cs")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Key().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Concat(MissingFieldText().Matches(File.ReadAllText(Path.Combine(folder, "Model", "MissingFields.cs"))).Select(m => m.Groups[1].Value))
            .Where(k => k.Length > 1 && k != "English text" && k != ", ")
            .Distinct().ToList();

        Assert.NotEmpty(keys);
        Assert.Empty(keys.Where(k => !have.ContainsKey(k)));
        Assert.All(have.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }
}
