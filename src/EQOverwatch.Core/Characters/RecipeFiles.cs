namespace EQOverwatch.Core.Characters;

/// <summary>One recipe from a <c>/outputfile recipes</c> file: the tradeskill and the item it makes.</summary>
public sealed record KnownRecipe(string Tradeskill, string Recipe);

/// <summary>
/// Reads the files <c>/outputfile recipes all</c> writes into the EverQuest folder, one per tradeskill:
/// <c>Name_server-Baking-Recipes.txt</c>, each line "recipe id, tab, recipe name". They list the recipes the character knows that still
/// count toward skill past the 300 cap.
/// </summary>
public static class RecipeFiles
{
    private const string Suffix = "-Recipes.txt";

    /// <summary>The character's recipes, by tradeskill then name; empty when there are no files or the folder is not set.</summary>
    public static IReadOnlyList<KnownRecipe> Read(string? eqFolder, string character, string server)
    {
        if (string.IsNullOrWhiteSpace(eqFolder) || character.Length == 0 || server.Length == 0 || !Directory.Exists(eqFolder))
        {
            return Array.Empty<KnownRecipe>();
        }

        string prefix = $"{character}_{server}-";
        var list = new List<KnownRecipe>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(eqFolder, prefix + "*" + Suffix))
            {
                string name = Path.GetFileName(path);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length <= prefix.Length + Suffix.Length)
                {
                    continue;
                }

                string skill = name[prefix.Length..^Suffix.Length];
                if (skill.Contains('-', StringComparison.Ordinal))
                {
                    continue; // another character whose name starts the same way cannot match, but an odd file name is skipped
                }

                list.AddRange(Parse(skill, File.ReadLines(path)));
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return list.OrderBy(r => r.Tradeskill, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Recipe, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The recipes in one file's lines ("1006\tUnfired Medium Container").</summary>
    public static IEnumerable<KnownRecipe> Parse(string tradeskill, IEnumerable<string> lines)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            int tab = line.IndexOf('\t');
            string recipe = (tab >= 0 ? line[(tab + 1)..] : line).Trim();
            if (recipe.Length > 0 && seen.Add(recipe))
            {
                yield return new KnownRecipe(tradeskill, recipe);
            }
        }
    }
}
